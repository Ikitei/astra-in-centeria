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
        bool carrying, warned, announced, following;
        float nextScan, nextShot, deadline, nextRoute;
        int lastFrame;
        int missing;
        float explainAfter;
        Gait gait;
        NavMeshPath path;
        Vector3 waypoint, lastGoal, lastParcel;
        readonly Spark spark = new Spark();

        void Awake()
        {
            fight = Config.Bind("Companion", "Combat", true, "Help during solo battles.");
            fetch = Config.Bind("Companion", "Fetch", true, "Bring loose equipment and needed healing drops.");
            animationFacts = Config.Bind("Companion", "AnimationFacts", false, "Send Cinderia facts to an animation pack that declares them.");
            var integration = AstraSdk.Register(MyPluginInfo.PLUGIN_GUID, "Cinderia");
            integration.Defaults.Flat = false;
            integration.Defaults.Scale = 0.94f;
            integration.Defaults.KeepDistance = 1.25f;
            integration.Defaults.FollowStart = 1.85f;
            integration.Defaults.TeleportDistance = 5.8f;
            integration.Defaults.RoamRadius = 0;
            integration.Defaults.GroundLayers = "Ground";
            integration.UseCamera(World.CameraForGame).UsePlayer(World.Locate).UseBrain(this)
                .DeclareParam("in_battle", ParamType.Bool)
                .DeclareParam("assisting", ParamType.Bool)
                .DeclareParam("fetching", ParamType.Bool)
                .DeclareParam("carrying", ParamType.Bool);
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
            nextRoute = 0;
        }

        public void Step(FrameContext f)
        {
            try
            {
                Tick(f);
                if (GameType.Missing.Count > missing)
                {
                    missing = GameType.Missing.Count;
                    Logger.LogWarning("Cinderia missing members: " + string.Join(", ", GameType.Missing));
                }
            }
            catch (Exception e)
            {
                Cancel();
                if (!warned) { Warn("follow fallback", e); warned = true; }
                f.Default.Step(f);
            }
        }

        void Tick(FrameContext f)
        {
            var h = f.Her;
            if (!(f.Player is PlayerInfo p) || !p.Root)
            {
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
                f.Default.Step(f);
                return;
            }

            var now = Time.time;
            // Unity 6 changed the type of Scene.handle. Track the actual room and player.
            if (!ReferenceEquals(hero, actor) || !ReferenceEquals(room, wave))
            {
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
            if (Time.frameCount - lastFrame > 3) { Cancel(); spark.Clear(); }
            lastFrame = Time.frameCount;
            var player = p.Feet;
            var side = World.Horizontal(f.Camera.transform.right).normalized;
            float keep = Mathf.Clamp(f.Follow.KeepDistance, 0.65f, 2.6f);
            Vector3 home = player + (side - World.Horizontal(p.Forward) * 0.36f).normalized * keep;
            if (!InView(f.Camera, home, 0.1f)) home = player - side * keep;
            bool nav = Floor(player, 1.4f, out Vector3 feet);
            if (nav && !Floor(home, 1.1f, out home)) home = feet;
            if (!nav) feet = player;

            float distance = Vector3.Distance(player, h.Position);
            if (!h.Placed || distance > Mathf.Max(keep + 1, parcel ? Mathf.Max(10.5f, f.Follow.TeleportDistance) : f.Follow.TeleportDistance)
                || (!InView(f.Camera, h.Position, 0.015f) && InView(f.Camera, player, 0.1f)))
            {
                Cancel();
                h.Position = home;
                h.Facing = -side;
                h.Placed = true;
                h.Airborne = false;
                h.Cut();
                gait = Gait.Standing(h.Facing);
                following = false;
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
            bool active = World.CanHelp(actor, wave) && InView(f.Camera, player, 0f);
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
                if (distance > Mathf.Max(f.Follow.FollowStart, keep + 0.35f) || distance < keep * 0.55f)
                    following = true;
                if (Near(home, h.Position, 0.34f)) following = false;
                if (!following) goal = h.Position;
            }
            Walk(h, goal, dt, nav, now);
            if (parcel && carrying && World.CanHelp(hero, room)) Bring(h.Position, feet);
            if (animationFacts.Value)
            {
                f.Params.Set("fetching", parcel != null);
                f.Params.Set("carrying", carrying);
            }

            bool fired = false;
            if (active && battle && fight.Value && combatErrors < 3 && strike != null && now >= nextShot)
            {
                nextShot = now + 0.16f;
                var target = ChooseEnemy(f.Camera, h.Position, player, nav);
                if (target && World.CanHelp(hero, room) && World.Fighting(room) && World.Enemy(target))
                {
                    var aim = target.transform.position;
                    var origin = h.Position + Vector3.up * (f.HerHeight * 0.59f);
                    Face(h, aim - h.Position, 1f);
                    try
                    {
                        nextShot = now + 1.05f;
                        var result = strike.Apply(hero, target, origin);
                        spark.Start(f.Camera, origin, aim + Vector3.up * 0.65f);
                        fired = true;
                        hits++;
                        if (hits <= 3 || hits % 10 == 0 || !target || !World.Enemy(target))
                            Logger.LogInfo($"Cinderia companion hit. Damage={result:0.##}, count={hits}, target inactive={!target || !World.Enemy(target)}.");
                    }
                    catch (Exception e)
                    {
                        combatErrors++;
                        nextShot = now + 2;
                        Warn("hit interrupted", e);
                    }
                }
            }
            if (!fired && gait.Speed > 0.08f) Face(h, gait.Direction, dt);
            else if (!fired && !spark.Active) Face(h, player - h.Position, dt);
            if (animationFacts.Value) f.Params.Set("assisting", spark.Active);
        }

        MonoBehaviour ChooseEnemy(Camera camera, Vector3 from, Vector3 player, bool nav)
        {
            var all = World.Actors;
            if (all == null) return null;
            MonoBehaviour best = null;
            float nearest = 7.5f;
            foreach (var candidate in all)
            {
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
            if (parcel || now < nextScan) return;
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

        void Walk(Her h, Vector3 goal, float dt, bool nav, float now)
        {
            var start = h.Position;
            if (nav && Floor(start, 0.8f, out var ground))
            {
                start = ground;
                if (Floor(goal, 0.8f, out var dest)) goal = dest;
                if (NavMesh.Raycast(start, goal, out _, Walkable))
                {
                    if (now >= nextRoute || !Near(goal, lastGoal, 0.55f) || Near(start, waypoint, 0.35f))
                    {
                        nextRoute = now + 0.28f;
                        lastGoal = goal;
                        path ??= new NavMeshPath();
                        if (!NavMesh.CalculatePath(start, goal, Walkable, path)
                            || path.status != NavMeshPathStatus.PathComplete || path.corners.Length < 2)
                        {
                            gait.Stop();
                            Cancel();
                            return;
                        }
                        waypoint = path.corners[1];
                    }
                    goal = waypoint;
                }
                else nextRoute = 0;
            }
            var delta = gait.Walk(start, goal, Gait.Top, dt);
            var next = start + delta;
            if (nav)
            {
                if (NavMesh.Raycast(start, next, out var wall, Walkable)) next = wall.position;
                if (!Floor(next, 0.45f, out var result) || !Near(start, result, 0.9f))
                {
                    gait.Stop();
                    return;
                }
                next = result;
            }
            else next.y = goal.y;
            h.Position = next;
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
