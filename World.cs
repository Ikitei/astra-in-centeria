using System;
using System.Collections;
using System.Reflection;
using Astra.Sdk;
using UnityEngine;

namespace AstraCinderia
{
    // These names are the game's API. No reference to its assemblies goes into our DLL.
    internal static class World
    {
        static readonly GameType Game = GameType.Find("Game");
        static readonly GameType Hero = GameType.Find("Character");
        static readonly GameType Unit = GameType.Find("Unit");
        static readonly GameType Waves = GameType.Find("WavesManager");
        static readonly GameType Server = GameType.Find("NetworkServer", "Mirror");
        static readonly GameType Network = GameType.Find("NetworkBehaviour", "Mirror");
        static readonly Member<Camera> Main = Game.Member<Camera>("mainCamera");
        static readonly Member<bool> Local = Network.Member<bool>("isLocalPlayer");
        static readonly Member<bool> Dying = Hero.Member<bool>("死亡中");
        static readonly Member<bool> Scripted = Hero.Member<bool>("isSystemForce");
        static readonly Member<bool> Locked = Game.Member<bool>("禁止主角战斗");
        static readonly Member<bool> Cutscene = Waves.Member<bool>("过场中");
        static readonly Member<bool> Finale = Waves.Member<bool>("boss死亡演出中");
        static readonly Member<bool> InBattle = Waves.Member<bool>("战斗中");
        static readonly Member<float> Health = Unit.Member<float>("hp");
        static readonly Member<float> MaxHealth = Unit.Member<float>("HpMax");
        static readonly Member<Renderer> Body = Unit.Member<Renderer>("_renderer");
        static readonly Member<object> Manager = Game.Member<object>("units");
        static readonly Member<IEnumerable> Units = GameType.Find("UnitsManager").Member<IEnumerable>("Units");

        public static MonoBehaviour Player => Hero.Static<MonoBehaviour>("Inst");
        public static MonoBehaviour Room => Waves.Static<MonoBehaviour>("Inst");
        public static bool Fighting(object room) => InBattle.Get(room);
        public static bool Hurt(object player) => Health.Get(player, float.MaxValue) < MaxHealth.Get(player);
        public static bool Living(MonoBehaviour p) =>
            p && p.isActiveAndEnabled && !Dying.Get(p, true) && Health.Get(p) > 0f;
        public static IEnumerable Actors => Units.Get(Manager.Get(Game.Static<object>("Inst")));

        public static Camera CameraForGame()
        {
            var g = Game.Static<MonoBehaviour>("Inst");
            var cam = g ? Main.Get(g) : null;
            return cam && cam.isActiveAndEnabled && !cam.targetTexture ? cam : Camera.main;
        }

        public static PlayerInfo? Locate(Camera camera)
        {
            var p = Player;
            if (!Living(p) || Game.Static<object>("进入下一关中") is true) return null;
            var t = p.transform;
            return new PlayerInfo { Feet = t.position, Forward = Horizontal(t.forward).normalized,
                Root = p.gameObject, Grounded = true, Height = 0f };
        }

        public static Vector3 Horizontal(Vector3 v) => new Vector3(v.x, 0, v.z);

        // Mirror also runs for solo play. LocalConnection must be the ONLY server connection.
        public static bool CanHelp(MonoBehaviour p, MonoBehaviour room)
        {
            if (!AstraSdk.Connected || !AstraSdk.Drawn || !Living(p) || !room || !room.isActiveAndEnabled
                || Time.timeScale <= 0 || !Application.isFocused || !Local.Get(p)
                || !Server.Static<bool>("activeHost") || !Server.Static<bool>("active")) return false;
            var local = Server.Static<object>("localConnection");
            var connections = Server.Static<IDictionary>("connections");
            if (local == null || connections == null || connections.Count != 1 ||
                !ReferenceEquals(connections[0], local)) return false;
            var game = Game.Static<MonoBehaviour>("Inst");
            return game && Game.Static<bool>("局内") && Game.Static<object>("pause") is false
                && Game.Static<object>("进入下一关中") is false && !Locked.Get(game, true)
                && !Cutscene.Get(room, true) && !Finale.Get(room, true) && !Scripted.Get(p, true);
        }

        internal static string Status(MonoBehaviour p, MonoBehaviour room)
        {
            var game = Game.Static<MonoBehaviour>("Inst");
            return $"drawn={AstraSdk.Drawn}, local={Local.Get(p)}, host={Server.Static<bool>("activeHost")}, "
                 + $"connections={Server.Static<IDictionary>("connections")?.Count}, run={Game.Static<bool>("局内")}, "
                 + $"pause={Game.Static<object>("pause")}, locked={Locked.Get(game)}, "
                 + $"cinematic={Cutscene.Get(room) || Finale.Get(room)}, scripted={Scripted.Get(p)}";
        }

        static readonly GameType Creep = GameType.Find("Creep");
        static readonly Member<bool> Spawning = Creep.Member<bool>("出生中");
        static readonly Member<bool> Sleeping = Creep.Member<bool>("发呆中");
        static readonly Member<bool> Charmed = Unit.Member<bool>("魅惑");
        static readonly Member<bool> Hidden = Unit.Member<bool>("不显示");
        static readonly Member<bool> Immortal = Unit.Member<bool>("不死");
        static readonly Member<bool> Protected = Unit.Member<bool>("无敌");
        static readonly Member<bool> Immune = Unit.Member<bool>("伤害免疫");
        static readonly Member<float> Predicted = Unit.Member<float>("hp本地预测是这个数");

        public static bool Enemy(MonoBehaviour e) =>
            e && e.isActiveAndEnabled && Creep.ClrType?.IsInstanceOfType(e) == true
            && e.CompareTag("Creep") && Health.Get(e) > 0 && Predicted.Get(e) > 0
            && !Charmed.Get(e, true) && !Spawning.Get(e, true) && !Sleeping.Get(e, true)
            && !Hidden.Get(e, true) && !Protected.Get(e, true) && !Immune.Get(e, true)
            && !Immortal.Get(e, true) && Body.Get(e) is Renderer r && r && r.enabled;

        static readonly GameType Pickup = GameType.Find("可拾取物");
        static readonly GameType Gear = GameType.Find("道具");
        static readonly GameType Medicine = GameType.Find("回血道具");
        static readonly Member<bool> Taken = Pickup.Member<bool>("isPicked");
        static readonly Member<bool> Selected = Pickup.Member<bool>("isSelected");
        static readonly Member<bool> Flying = Gear.Member<bool>("跳跃中");
        static readonly Member<object> Card = Gear.Member<object>("card");
        static readonly Member<bool> Used = Medicine.Member<bool>("捡过");
        public static IList Drops => Pickup.Static<IList>("所有可拾取物");

        // Only standalone, freely available pickups. Exclude shops, paid offers, choice
        // pedestals, chests, portals, and scenery even when they inherit from a supported type.
        public static string Kind(MonoBehaviour item) => item.GetType().FullName;
        public static bool IsSelected(MonoBehaviour item) => Selected.Get(item);
        public static bool IsMedicine(MonoBehaviour item) => item.GetType() == Medicine.ClrType;
        public static bool Eligible(MonoBehaviour item, bool hurt, bool fighting)
        {
            if (!item || !item.isActiveAndEnabled || Selected.Get(item, true)) return false;
            // A health drop disables manual pickup before it lands. Its own Update consumes it
            // on contact. Never call OnPick, pay for an item, or make a reward choice.
            if (IsMedicine(item)) return hurt && Taken.Get(item) && !Used.Get(item, true);
            if (fighting || Taken.Get(item, true)) return false;
            if (item.GetType() == Gear.ClrType) return !Flying.Get(item, true) && Card.Get(item) != null;
            switch (Kind(item))
            {
                case "Rogue.Items.可拾取魔卡":
                case "Rogue.Items.蛋糕":
                case "Rogue.Items.药水":
                case "Rogue.Items.加血上限道具":
                case "Rogue.Items.BOSS回血道具":
                    return true;
                default: return false;
            }
        }

        static readonly GameType Supply = GameType.Find("物资");
        static readonly GameType Coin = GameType.Find("钱");
        static readonly GameType Shard = GameType.Find("道具碎片");
        static readonly Member<bool> Collected = Supply.Member<bool>("已捡");
        static readonly Member<bool> Toss = Supply.Member<bool>("定点抛射中");
        static readonly Member<float> Age = Supply.Member<float>("timer");
        static readonly Member<bool> CoinFx = Coin.Member<bool>("只表现不结算");
        static readonly Member<bool> ShardFx = Shard.Member<bool>("只表现不结算");
        static readonly Member<bool> CoinOther = Coin.Member<bool>("不找主角");
        static readonly Member<bool> ShardOther = Shard.Member<bool>("不找主角");
        static readonly MethodInfo Hit = Supply.ClrType?.GetMethod("Hit", Type.EmptyTypes);
        public static IList Resources => Supply.Static<IList>("所有物资");

        public static bool Loose(MonoBehaviour item)
        {
            if (!item || !item.isActiveAndEnabled || Collected.Get(item, true)
                || Toss.Get(item, true) || Age.Get(item) < 0.18f || Hit == null) return false;
            if (item.GetType() == Coin.ClrType)
                return !CoinFx.Get(item, true) && !CoinOther.Get(item, true);
            if (item.GetType() == Shard.ClrType)
                return !ShardFx.Get(item, true) && !ShardOther.Get(item, true);
            return Kind(item) == "Rogue.Items.书页" || Kind(item) == "Rogue.Items.蜡烛"
                || Kind(item) == "Rogue.Items.石块";
        }

        // The virtual pickup removes the object from the live list and settles pending
        // resources. Do not write inventory, money, or save data ourselves.
        public static bool Gather(MonoBehaviour item)
        {
            if (!Loose(item) || Resources?.Contains(item) != true) return false;
            Hit.Invoke(item, null);
            return !item || !item.isActiveAndEnabled || Collected.Get(item);
        }

        // Use the normal hit pipeline (including dodge, armour, shields, death and loot).
        // The struct is boxed once for each strike. Never modify an ongoing skill's context.
        internal sealed class Strike
        {
            readonly Member<object> stats = Unit.Member<object>("属性");
            readonly Member<object> light = Hero.Member<object>("LightAttack");
            readonly Member<float> power = GameType.Find("Skill").Member<float>("ATK");
            readonly MethodInfo create, clone, damage, targetFor;
            readonly FieldInfo source, amount, snapshot, crit;

            public Strike()
            {
                var asm = Hero.ClrType.Assembly;
                var ctx = asm.GetType("Rogue.Skills.Context", true);
                var actor = asm.GetType("Rogue.Units.Unit", true);
                var attributes = asm.GetType("UnitAttributesManager", true);
                create = ctx.GetMethod("GetFromPool", new[] { asm.GetType("Rogue.Skills.Skill", true),
                    asm.GetType("Rogue.Target", true) });
                targetFor = asm.GetType("Rogue.Target", true).GetMethod("op_Implicit", new[] { actor });
                clone = attributes.GetMethod("Clone", Type.EmptyTypes);
                damage = actor.GetMethod("TakeDamage", new[] { ctx, typeof(Vector3) });
                source = ctx.GetField("unit");
                amount = ctx.GetField("伤害");
                snapshot = ctx.GetField("属性");
                crit = ctx.GetField("暴击伤害");
                if (actor != Unit.ClrType || targetFor == null || create?.ReturnType != ctx || !create.IsStatic
                    || damage?.ReturnType != typeof(float) || clone?.ReturnType != attributes
                    || source?.FieldType != actor || amount?.FieldType != typeof(float)
                    || snapshot?.FieldType != attributes || crit?.FieldType != typeof(float))
                    throw new MissingMemberException("Cinderia damage API changed");
            }

            public float Apply(MonoBehaviour player, MonoBehaviour enemy, Vector3 origin)
            {
                var attributes = stats.Get(player);
                if (attributes == null) return 0;
                // Kill events dereference the source skill even for a hit without a projectile.
                var skill = light.Get(player) as MonoBehaviour;
                if (!skill) return 0;
                var target = targetFor.Invoke(null, new object[] { enemy });
                if (target == null) return 0;
                var value = power.Get(skill);
                // Some attacks are containers for secondary skills and have zero base power.
                float hit = value > 0 ? Mathf.Clamp(value * 0.55f, 3f, 36f) : 6f;
                var context = create.Invoke(null, new object[] { skill, target });
                source.SetValue(context, player);
                amount.SetValue(context, hit);
                snapshot.SetValue(context, clone.Invoke(attributes, null));
                crit.SetValue(context, 1f);
                return (float)damage.Invoke(enemy, new object[] { context, origin });
            }
        }
    }
}
