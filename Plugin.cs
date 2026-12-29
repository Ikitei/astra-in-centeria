using System;
using System.Collections.Generic;
using Astra.Bridge;
using Astra.Sdk;
using BepInEx;
using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.AI;

namespace AstraCinderia
{
    [BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
    [BepInDependency(AstraSdk.Guid, AstraSdk.Dependency)]
    public sealed class Plugin : BaseUnityPlugin, IBrain
    {
        ConfigEntry<bool> fight, fetch, animationFacts;
        readonly Spark gathering = new Spark();
        float nextResource;
        int collected, hits, resourceErrors, combatErrors;
        string lastKinds;
        World.Strike strike;
        readonly HashSet<int> delivered = new HashSet<int>();
        readonly Dictionary<int, float> firstSeen = new Dictionary<int, float>();
        MonoBehaviour hero, room, parcel;
        bool anchored, catchingUp, checkingFloor;
        float floorSince;
        Vector3 previousFeet;
        Vector3 lastPosition, lastFacing;
        MonoBehaviour lastRoom;
        bool pivoting;
        int pace;
        bool carrying, warned, announced, following;
        float nextScan, nextShot, deadline, nextRoute;
        int lastFrame;
        int missing;
        float explainAfter;
        Gait gait;
        NavMeshPath path;
        Vector3 lastGoal, lastParcel;
        Vector3[] route;
        int corner, routesLogged;
        float nextPathWarning;
        readonly Spark spark = new Spark();

        static readonly string[] FreeSteps = { "ci_idle", "ci_tiny", "ci_short", "ci_walk", "ci_run" };
        static readonly string[] LoadedSteps = { "ci_hold", "ci_tiny_loaded", "ci_short_loaded", "ci_carry", "ci_hurry" };
        static readonly string[] Moves = { "ci_hold", "ci_tiny", "ci_short", "ci_tiny_loaded", "ci_short_loaded", "ci_idle", "ci_guard", "ci_walk", "ci_run", "ci_pickup",
            "ci_turn", "ci_turn_loaded", "ci_carry", "ci_hurry", "ci_offer", "ci_cast", "ci_victory" };
        float bendUntil, offerUntil, castUntil, cheerUntil;
        bool wasFighting, winding;
        MonoBehaviour focus;
        float releaseAt;
        const float Windup = .13f;
        const float CastTime = .46f;

        void ClearAim()
        {
            focus = null;
            winding = false;
            castUntil = 0;
        }
        ConfigEntry<bool> movesEnabled;

        void Awake()
        {
            movesEnabled = Config.Bind("Companion", "EmberMoves", true, "Enable the Cinderia animation pack.");
            fight = Config.Bind("Companion", "Combat", true, "Help during solo battles.");
            fetch = Config.Bind("Companion", "Fetch", true, "Bring loose equipment and needed healing drops.");
            animationFacts = Config.Bind("Companion", "AnimationFacts", false, "Send Cinderia facts to an animation pack that declares them.");
            var integration = AstraSdk.Register(MyPluginInfo.PLUGIN_GUID, "Cinderia");
            integration.Defaults.Flat = false;
            integration.Defaults.Scale = 0.94f;
            integration.Defaults.KeepDistance = 1.25f;
            integration.Defaults.FollowStart = 1.85f;
            integration.Defaults.RoamRadius = 0;
            integration.Defaults.GroundLayers = "Ground";
            integration.UseCamera(World.CameraForGame).UsePlayer(World.Locate).UseBrain(this)
                .DeclareParam("in_battle", ParamType.Bool)
                .DeclareParam("assisting", ParamType.Bool)
                .DeclareParam("fetching", ParamType.Bool)
                .DeclareParam("carrying", ParamType.Bool);
            foreach (string move in Moves) integration.DeclareParam(move, ParamType.Bool);
            integration.UseLook(0.17f, 1.13f).UseAmbient(() => new AmbientLight(
                new Color(.62f,.72f,.79f), new Color(.34f,.39f,.46f), new Color(.15f,.115f,.15f)));
            try { strike = new World.Strike(); }
            catch (Exception e) { Warn("combat unavailable", e); }
            Logger.LogInfo($"Cinderia companion ready. Combat={fight.Value && strike != null}, fetch={fetch.Value}.");
        }

        void Warn(string feature, Exception e)
        {
            var error = e.GetBaseException();
            Logger.LogWarning($"Cinderia {feature} ({error.GetType().Name}): {error.Message}\n{error.StackTrace}");
        }

        void Cancel()
        {
            parcel = null;
            carrying = false;
            bendUntil = 0;
        }

        public void Step(FrameContext f)
        {
            try
            {
                Tick(f);
                if (f.Her.Placed)
                {
                    anchored = true;
                    lastPosition = f.Her.Position;
                    lastFacing = f.Her.Facing;
                }
                if (GameType.Missing.Count > missing)
                {
                    missing = GameType.Missing.Count;
                    Logger.LogWarning("Cinderia missing members: " + string.Join(", ", GameType.Missing));
                }
            }
            catch (Exception e)
            {
                Cancel();
                if (!warned) { Warn("movement paused", e); warned = true; }
                // The stock follower can warp. Hold our last valid pose and retry next frame.
                f.Her.Placed = anchored;
                if (anchored) { f.Her.Position = lastPosition; f.Her.Facing = lastFacing; }
            }
        }

        void Tick(FrameContext f)
        {
            var h = f.Her;
            if (!(f.Player is PlayerInfo p) || !p.Root)
            {
                checkingFloor = false;
                if (World.ChangingRoom || (hero && !World.Living(hero))) anchored = false;
                h.Placed = false;
                Cancel();
                spark.Clear();
                return;
            }
            var actor = World.Player;
            var wave = World.Room;
            if (!World.Living(actor) || actor.gameObject != p.Root)
            {
                Cancel();
                h.Placed = false;
                return;
            }

            var now = Time.time;
            // A missing camera or a momentarily absent wave is not a location change.
            if (!ReferenceEquals(hero, actor) ||
                (wave && !ReferenceEquals(lastRoom, null) && !ReferenceEquals(lastRoom, wave)))
                anchored = false;
            if (wave) lastRoom = wave;
            // Unity 6 changed the type of Scene.handle. Track the actual room and player.
            if (!ReferenceEquals(hero, actor) || !ReferenceEquals(room, wave))
            {
                checkingFloor = false;
                wasFighting = false;
                offerUntil = castUntil = cheerUntil = 0;
                hero = actor;
                room = wave;
                explainAfter = now + 3f;
                announced = false;
                lastKinds = null;
                combatErrors = resourceErrors = 0;
                gathering.Clear();
                h.Placed = false;
                delivered.Clear();
                firstSeen.Clear();
                nextShot = now + 0.4f;
                nextScan = now;
                spark.Clear();
                Cancel();
            }
            if (Time.frameCount - lastFrame > 3) { ClearAim(); Cancel(); spark.Clear(); }
            lastFrame = Time.frameCount;
            var player = p.Feet;
            var side = World.Horizontal(f.Camera.transform.right).normalized;
            float keep = Mathf.Clamp(f.Follow.KeepDistance, 0.65f, 2.6f);
            Vector3 home = player + (side - World.Horizontal(p.Forward) * 0.36f).normalized * keep;
            if (!InView(f.Camera, home, 0.1f)) home = player - side * keep;
            bool nav = Floor(player, 1.4f, out Vector3 feet);
            if (!anchored)
            {
                // Loading can expose a placeholder character transform before the map exists.
                // Require a continuous stretch of visible, walkable player positions.
                h.Placed = false;
                if (!nav || !InView(f.Camera, player, .01f) ||
                    World.Horizontal(feet-player).sqrMagnitude > .36f)
                {
                    checkingFloor = false;
                    return;
                }
                if (!checkingFloor || !Near(previousFeet, feet, 1.1f))
                {
                    checkingFloor = true;
                    floorSince = now;
                }
                previousFeet = feet;
                if (now - floorSince < .65f) return;
                checkingFloor = false;
            }
            if (nav)
            {
                // Sampling alone may find an isolated polygon on the other side of a wall.
                if (!Floor(home, .55f, out home) || NavMesh.Raycast(feet, home, out _, Walkable))
                {
                    if (!Floor(feet - side * keep, .55f, out home) ||
                        NavMesh.Raycast(feet, home, out _, Walkable)) home = feet;
                }
            }
            else feet = player;

            float distance = Vector3.Distance(player, h.Position);
            if (anchored && !h.Placed)
            {
                h.Position = lastPosition;
                h.Facing = lastFacing;
                h.Placed = true;
                h.Airborne = false;
                distance = Vector3.Distance(player, h.Position);
            }
            if (!anchored)
            {
                Cancel();
                ClearAim();
                Logger.LogInfo($"Cinderia grounded spawn, distance={Vector3.Distance(player, home):0.00}.");
                h.Position = home;
                h.Facing = -side;
                h.Placed = true;
                h.Airborne = false;
                route = null;
                nextRoute = 0;
                h.Cut();
                pivoting = false;
                pace = 0;
                gait = Gait.Standing(h.Facing);
                catchingUp = following = false;
                distance = Vector3.Distance(player, home);
            }

            bool battle = wave && World.Fighting(wave);
            if (animationFacts.Value)
            {
                f.Params.Set("in_battle", battle);
                f.Params.Set("assisting", false);
                f.Params.Set("fetching", false);
                f.Params.Set("carrying", false);
            }
            if (f.DeltaTime <= 0 || !Application.isFocused) return;
            if (!nav)
            {
                // A dash or a disappearing mesh must never send her walking into the void.
                ClearAim();
                Cancel();
                gait.Stop();
                pace = 0;
                Animate(f, "ci_idle");
                return;
            }
            // Finish the return trip before starting new interactions from off screen.
            bool regroup = !parcel && distance > (catchingUp ? keep + .65f : 5.8f);
            if (regroup != catchingUp)
            {
                catchingUp = regroup;
                Logger.LogInfo($"Cinderia catch-up {(regroup ? "started" : "finished")}, distance={distance:0.00}.");
            }
            bool active = !regroup && World.CanHelp(actor, wave) && InView(f.Camera, player, 0f);
            if (wasFighting && !battle && active) cheerUntil = now + 1.15f;
            wasFighting = active && battle;
            if (active && !announced)
            {
                announced = true;
                Logger.LogInfo($"Cinderia solo ready. Local hero found, navigation={nav}, camera={f.Camera.name}.");
            }
            if (!announced && battle && now > explainAfter)
            {
                explainAfter = now + 20f;
                Logger.LogInfo($"Cinderia waiting. {World.Status(actor, wave)}, navigation={nav}.");
            }
            if (active && fetch.Value && now >= nextResource && resourceErrors < 3)
            {
                nextResource = now + 0.09f;
                try { CollectResources(f, feet); }
                catch (Exception e)
                {
                    resourceErrors++;
                    nextResource = now + 2;
                    Warn("resource pickup", e);
                }
            }
            // Finish the hand-off facing the hero, unless combat or distance takes priority.
            if (now < offerUntil && movesEnabled.Value && active && !battle && distance < 2.2f)
            {
                gait.Stop();
                pace = 0;
                Face(h, player - h.Position, Mathf.Min(f.DeltaTime, .08f));
                Animate(f, "ci_offer");
                return;
            }
            offerUntil = 0;
            if (!active || !nav || !fetch.Value)
                Cancel();
            else
                CheckParcel(f.Camera, feet, now, battle);

            var dt = Mathf.Min(f.DeltaTime, 0.08f);
            Vector3 goal = home;
            if (parcel)
            {
                if (!carrying && Near(h.Position, parcel.transform.position, 0.72f))
                {
                    if (movesEnabled.Value && !battle)
                    {
                        if (bendUntil == 0) bendUntil = now + .55f;
                        if (now < bendUntil)
                        {
                            gait.Stop();
                            pace = 0;
                            Face(h, parcel.transform.position - h.Position, dt);
                            Animate(f, "ci_pickup");
                            return;
                        }
                    }
                    carrying = true;
                    lastParcel = parcel.transform.position;
                    nextRoute = 0;
                }
                goal = carrying ? feet : parcel.transform.position;
                following = false;
            }
            else
            {
                // Hysteresis keeps her still between short steps and changes of facing.
                if (regroup || distance > Mathf.Max(f.Follow.FollowStart, keep + 0.35f) || distance < keep * 0.55f)
                    following = true;
                if (nav && !following && NavMesh.Raycast(h.Position, feet, out _, Walkable)) following = true;
                if (Near(home, h.Position, 0.34f) && !NavMesh.Raycast(h.Position, home, out _, Walkable)) following = false;
                if (!following) goal = h.Position;
                else if (regroup) goal = feet;
            }
            var beforeStep = h.Position;
            bool engaged = active && battle && fight.Value && combatErrors < 3 && strike != null;
            if (!engaged) ClearAim();
            // Finish an existing shot, but do not restart a turn every cooldown while
            // catching up or fetching medicine behind her.
            else if (winding || (!pivoting && !parcel))
                AimAndFire(f, player, nav, now, dt);

            // Aiming owns the facing during release. Never slide backwards under a shot.
            var course = World.Horizontal(goal - h.Position).normalized;
            bool shooting = winding || now < castUntil || spark.Active;
            if (shooting && (!following || course.x*h.Facing.x + course.z*h.Facing.z < .8f))
            {
                pivoting = false;
                gait = Gait.Standing(h.Facing);
            }
            else Walk(h, goal, dt, nav, now);
            if (parcel && carrying && World.CanHelp(hero, room)) Bring(h.Position, feet);
            if (animationFacts.Value)
            {
                f.Params.Set("fetching", parcel != null);
                f.Params.Set("carrying", carrying);
            }

            // Keep the exact shot bearing through recoil, even on a killing blow.
            if (!pivoting && !spark.Active && now >= castUntil && !winding)
            {
                if (gait.Speed > .08f) Face(h, gait.Direction, dt);
                else if (engaged && !parcel && focus && World.Enemy(focus) && Near(h.Position, focus.transform.position, 8f))
                    Face(h, focus.transform.position - h.Position, dt);
                else if (!engaged) Face(h, player - h.Position, dt);
            }
            if (animationFacts.Value) f.Params.Set("assisting", spark.Active);
            // Use the displacement that survived navigation, not the requested velocity.
            var travelled = World.Horizontal(h.Position - beforeStep).magnitude;
            float fraction = travelled / (Math.Max(.001f, dt) * Math.Max(.1f, Gait.Top));
            pace = Pace(fraction, pace);
            Animate(f, battle && now < castUntil ? "ci_cast" :
                now < offerUntil && !battle ? "ci_offer" :
                pivoting ? (carrying ? "ci_turn_loaded" : "ci_turn") :
                carrying ? LoadedSteps[pace] :
                pace > 0 ? FreeSteps[pace] :
                battle ? "ci_guard" : now < cheerUntil ? "ci_victory" : "ci_idle");
        }

        // Separate thresholds in each direction keep one clip playing near a boundary.
        // Always settle immediately when blocked, even with a nonzero gait.Speed.
        internal static int Pace(float fraction, int previous)
        {
            if (fraction < (previous == 0 ? .055f : .033f)) return 0;
            if (fraction < (previous <= 1 ? .165f : .12f)) return 1;
            if (fraction < (previous <= 2 ? .34f : .265f)) return 2;
            return fraction < (previous <= 3 ? .65f : .49f) ? 3 : 4;
        }

        void AimAndFire(FrameContext f, Vector3 player, bool nav, float now, float dt)
        {
            var h = f.Her;
            if (!winding)
            {
                if (now < nextShot) return;
                nextShot = now + .16f;
                focus = ChooseEnemy(f.Camera, h.Position, player, nav);
                if (!focus) return;
                if (following)
                {
                    // Keep firing ahead on the move. Defer a backwards shot until she catches up.
                    var bearing = World.Horizontal(focus.transform.position - h.Position).normalized;
                    if (bearing.x * h.Facing.x + bearing.z * h.Facing.z < .5f) return;
                }
                winding = true;
                releaseAt = now + (movesEnabled.Value ? Windup : 0f);
                castUntil = now + CastTime;
                nextShot = now + 1.05f;
            }
            // Do not redirect a charged strike to a different enemy across the room.
            if (!focus || !World.Enemy(focus) ||
                (now >= releaseAt && (now > releaseAt + .18f ||
                 ChooseEnemy(f.Camera, h.Position, player, nav, focus) != focus ||
                 !World.CanHelp(hero, room) || !World.Fighting(room))))
            {
                ClearAim();
                nextShot = now + .16f;
                return;
            }
            var aim = focus.transform.position;
            var direction = World.Horizontal(aim - h.Position);
            if (now < releaseAt)
            {
                if (direction.sqrMagnitude > .0001f)
                    h.Facing = Vector3.RotateTowards(h.Facing, direction.normalized, 31f * dt, 0f);
                return;
            }
            winding = false;
            if (direction.sqrMagnitude > .0001f) h.Facing = direction.normalized;
            var origin = h.Position + Vector3.up * (f.HerHeight * .71f);
            var muzzle = origin + h.Facing * Mathf.Min(direction.magnitude * .35f, f.HerHeight * .32f);
            try
            {
                var result = strike.Apply(hero, focus, origin);
                spark.Start(f.Camera, muzzle, aim + Vector3.up * .65f);
                hits++;
                if (hits <= 3 || hits % 10 == 0 || !focus || !World.Enemy(focus))
                    Logger.LogInfo($"Cinderia companion hit. Damage={result:0.##}, count={hits}, target inactive={!focus || !World.Enemy(focus)}.");
            }
            catch (Exception e)
            {
                ClearAim();
                combatErrors++;
                nextShot = now + 2;
                Warn("hit interrupted", e);
            }
        }

        void Animate(FrameContext f, string current)
        {
            foreach (string move in Moves)
                f.Params.Set(move, movesEnabled.Value && move == current);
        }

        MonoBehaviour ChooseEnemy(Camera camera, Vector3 from, Vector3 player, bool nav, MonoBehaviour required = null)
        {
            var all = World.Actors;
            if (all == null) return null;
            MonoBehaviour best = null;
            float nearest = 7.5f;
            foreach (var candidate in all)
            {
                if (required && !ReferenceEquals(candidate, required)) continue;
                if (!(candidate is MonoBehaviour e) || !World.Enemy(e)) continue;
                var pos = e.transform.position;
                float d = Vector3.Distance(pos, player);
                if (d > nearest || !Near(pos, from, 8f) || !InView(camera, pos, 0.025f)) continue;
                if (!nav || !Floor(pos, 1.75f, out var end) || !Floor(from, 0.8f, out var begin)
                    || NavMesh.Raycast(begin, end, out _, NavMesh.AllAreas)) continue;
                best = e;
                nearest = d;
            }
            return best;
        }

        void CollectResources(FrameContext f, Vector3 feet)
        {
            var supplies = World.Resources;
            if (supplies == null) return;
            // Call at most one pickup per scan. Hit can despawn or reorder the whole pool.
            for (int i = supplies.Count - 1; i >= 0; --i)
            {
                if (!(supplies[i] is MonoBehaviour item) || !World.Loose(item)) continue;
                var pos = item.transform.position;
                if (!Near(pos, feet, 9.5f) || !InView(f.Camera, pos, 0f)) continue;
                var kind = item.GetType().Name;
                if (!World.CanHelp(hero, room) || !World.Gather(item)) return;
                gathering.Start(f.Camera, pos, f.Her.Position + Vector3.up * (0.48f * f.HerHeight), true);
                if (++collected <= 4 || collected % 20 == 0)
                    Logger.LogInfo($"Cinderia collected resource. Type={kind}, count={collected}.");
                return;
            }
        }

        void CheckParcel(Camera camera, Vector3 feet, float now, bool battle)
        {
            var hurt = World.Hurt(hero);
            if (carrying && parcel && World.IsSelected(parcel)) MarkDelivered();
            if (parcel && (now > deadline || !World.Eligible(parcel, hurt, battle)
                || !Near(feet, parcel.transform.position, 10f)
                || (carrying && !Near(parcel.transform.position, lastParcel, 0.9f)))) Cancel();
            if (parcel || now < nextScan || (!battle && now < offerUntil)) return;
            Cancel();
            nextScan = now + 0.24f;
            if (battle && !hurt) return;
            var drops = World.Drops;
            if (drops == null) return;
            if (drops.Count > 0)
            {
                string kinds = "";
                for (int i = 0; i < drops.Count && i < 12; i++)
                    if (drops[i] is MonoBehaviour obj && obj) kinds += " " + obj.GetType().Name;
                if (kinds != lastKinds)
                {
                    Logger.LogInfo("Cinderia ground items:" + kinds);
                    lastKinds = kinds;
                }
            }
            float best = float.PositiveInfinity;
            for (int i = 0; i < drops.Count; i++)
            {
                if (!(drops[i] is MonoBehaviour drop) || !World.Eligible(drop, hurt, battle)) continue;
                int id = drop.GetInstanceID();
                if (delivered.Contains(id)) continue;
                if (!firstSeen.TryGetValue(id, out float seen)) { firstSeen[id] = now; continue; }
                if (now - seen < 0.65f) continue;
                Vector3 position = drop.transform.position;
                float d = Vector3.Distance(feet, position);
                if (d < 0.95f || d > 9f || !InView(camera, position, 0.02f)) continue;
                float score = d + (World.IsMedicine(drop) ? 0 : 10);
                if (score >= best || !Floor(position, 1.2f, out var end)
                    || NavMesh.Raycast(feet, end, out _, Walkable)) continue;
                parcel = drop;
                best = score;
                deadline = now + 9f;
            }
            if (parcel) Logger.LogInfo($"Cinderia fetching {parcel.GetType().Name}.");
        }

        void Bring(Vector3 at, Vector3 feet)
        {
            // Keep the real drop on a reachable floor, so an interruption never strands it in the air.
            if (!Floor(at, 0.55f, out var floor) || !Near(floor, lastParcel, 1.0f)
                || NavMesh.Raycast(floor, feet, out _, Walkable))
            {
                Cancel();
                return;
            }
            bool reached = Near(floor, feet, World.IsMedicine(parcel) ? 0.88f : 0.68f);
            parcel.transform.position = lastParcel = reached ? Vector3.Lerp(feet, floor, 0.65f) : floor;
            if (!reached) return;
            MarkDelivered();
        }

        void MarkDelivered()
        {
            offerUntil = Time.time + .62f;
            delivered.Add(parcel.GetInstanceID());
            Logger.LogInfo($"Cinderia companion delivered a drop. Type={parcel.GetType().Name}.");
            Cancel();
        }

        // Walkable is Unity's built-in area zero. Avoid trap areas for every hand-off.
        const int Walkable = 1;
        static bool Floor(Vector3 point, float radius, out Vector3 floor)
        {
            bool ok = NavMesh.SamplePosition(point, out var hit, radius, Walkable);
            floor = ok ? hit.position : point;
            return ok;
        }

        // Offset the path into free space. The raw corners often lie exactly on wall edges.
        static Vector3 ClearCorner(Vector3 from, Vector3 bend, Vector3 after)
        {
            var incoming = World.Horizontal(bend - from).normalized;
            var outgoing = World.Horizontal(after - bend).normalized;
            var outward = (incoming - outgoing).normalized;
            for (float margin = .32f; margin > .06f; margin *= .5f)
            {
                var candidate = bend + outward * margin;
                if (Floor(candidate, .055f, out var point) &&
                    !NavMesh.Raycast(from, point, out _, Walkable) &&
                    !NavMesh.Raycast(point, after, out _, Walkable)) return point;
            }
            return bend;
        }

        bool FindBend(Vector3 start, Vector3 goal, float now)
        {
            if (now >= nextRoute || !Near(goal, lastGoal, .65f) ||
                (route != null && (NavMesh.Raycast(start, route[corner], out _, Walkable) ||
                 (corner == route.Length-2 && Near(start, route[corner], .06f)))))
            {
                route = null;
                lastGoal = goal;
                nextRoute = now + .25f;
                path ??= new NavMeshPath();
                if (NavMesh.CalculatePath(start, goal, Walkable, path) &&
                    path.status == NavMeshPathStatus.PathComplete)
                {
                    var points = path.corners;
                    if (points.Length >= 3)
                    {
                        for (int i = 1; i < points.Length-1; i++)
                            points[i] = ClearCorner(points[i-1], points[i], points[i+1]);
                        route = points;
                        corner = 1;
                        nextRoute = now + 1.2f;
                        if (routesLogged++ < 4) Logger.LogInfo($"Cinderia detour: {points.Length-2} bends.");
                    }
                }
            }
            if (route == null)
            {
                if (now >= nextPathWarning)
                {
                    Logger.LogInfo($"Cinderia waiting for walkable path: gap={Vector3.Distance(start,goal):0.00}.");
                    nextPathWarning = now + 4;
                }
                return false;
            }
            // Skip only bends reachable in a straight line on the same walkable surface.
            for (int i = route.Length-2; i > corner; i--)
                if (!NavMesh.Raycast(start, route[i], out _, Walkable)) { corner = i; break; }
            return true;
        }

        void Walk(Her h, Vector3 goal, float dt, bool nav, float now)
        {
            bool bending = false;
            var start = h.Position;
            if (nav)
            {
                if (!Floor(start, 0.8f, out var ground))
                {
                    gait.Stop();
                    pivoting = false;
                    return;
                }
                start = ground;
                if (Floor(goal, 0.8f, out var dest)) goal = dest;
                if (NavMesh.Raycast(start, goal, out _, Walkable))
                {
                    if (!FindBend(start, goal, now))
                    {
                        gait.Stop();
                        pivoting = false;
                        if (parcel) Cancel();
                        return;
                    }
                    bending = true;
                    goal = route[corner];
                }
                else { route = null; nextRoute = 0; }
            }
            // Turn toward the next reachable corner, not through the wall toward the hero.
            // Separate entry and exit thresholds avoid toggling near the cutoff.
            var toward = World.Horizontal(goal - start);
            if (toward.sqrMagnitude > .09f)
            {
                var forward = h.Facing;
                double angle = Math.Atan2(forward.z * toward.x - forward.x * toward.z,
                                          forward.x * toward.x + forward.z * toward.z);
                double degrees = Math.Abs(angle) * 180 / Math.PI;
                if (degrees >= (pivoting ? 9 : 65))
                {
                    pivoting = true;
                    double step = Math.Sign(angle) * Math.Min(Math.Abs(angle), dt * 7.4);
                    float c = (float)Math.Cos(step), s = (float)Math.Sin(step);
                    h.Facing = new Vector3(c * forward.x + s * forward.z, 0,
                                           c * forward.z - s * forward.x).normalized;
                    gait = Gait.Standing(h.Facing);
                    return;
                }
                if (pivoting) gait = Gait.Standing(toward.normalized);
            }
            pivoting = false;
            // A bend is not a destination: the normal 0.3-unit stop radius would
            // leave her stranded before she can see the next leg.
            var delta = bending ? gait.Walk(start, goal, route[corner+1], Gait.Top, dt)
                                : gait.Walk(start, goal, Gait.Top, dt);
            if (bending && toward.magnitude < .4f)
                delta = toward.normalized * Mathf.Min(toward.magnitude, delta.magnitude);
            var next = start + delta;
            if (nav)
            {
                if (NavMesh.Raycast(start, next, out _, Walkable))
                {
                    // Momentum can point into a wall while the planned segment is clear.
                    // Redirect this frame along that segment without crossing the edge.
                    var along = start + toward.normalized * Mathf.Min(toward.magnitude, delta.magnitude);
                    if (NavMesh.Raycast(start, along, out _, Walkable))
                    {
                        nextRoute = 0;
                        gait.Stop();
                        return;
                    }
                    next = along;
                    gait = Gait.Standing(toward.normalized);
                    gait.Speed = delta.magnitude / Math.Max(.001f, dt);
                }
                if (!Floor(next, 0.45f, out var result) || !Near(start, result, 0.9f))
                {
                    gait.Stop();
                    return;
                }
                next = result;
            }
            else next.y = goal.y;
            // A NavMesh sample can land on a different ledge. Never snap to it.
            var stepVector = next - h.Position;
            float budget = Gait.Top * dt;
            h.Position += stepVector.sqrMagnitude > budget * budget ? stepVector.normalized * budget : stepVector;
        }

        static void Face(Her h, Vector3 toward, float dt)
        {
            var direction = World.Horizontal(toward);
            if (direction.sqrMagnitude > 0.001f)
                h.Facing = Vector3.RotateTowards(h.Facing, direction.normalized, 7f * dt, 0f);
        }

        static bool Near(Vector3 a, Vector3 b, float r) => (a - b).sqrMagnitude <= r * r;

        static bool InView(Camera camera, Vector3 point, float margin)
        {
            var p = camera.WorldToViewportPoint(point);
            return p.z > 0 && p.x > margin && p.x < 1 - margin && p.y > margin && p.y < 1 - margin;
        }

        void OnGUI()
        {
            spark.Paint();
            gathering.Paint();
        }
    }
}
