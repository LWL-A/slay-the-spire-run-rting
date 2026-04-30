using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Threading;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Entities.Orbs;
using MegaCrit.Sts2.Core.ValueProps;
using MegaCrit.Sts2.Mods.DPS;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Game.PeerInput;

namespace DPSModMain
{
    [HarmonyPatch]
    public static class HookPatches
    {
        private static int _playerTurnIndex;
        public static readonly AsyncLocal<int> CurrentBaseDamage = new();
        public static readonly AsyncLocal<Player> CurrentActionSource = new();
        // “借刀杀人”类 Buff（如 TagTeam）在本次攻击中指定的真正施加者
        public static readonly AsyncLocal<Player> CurrentBorrowedAttackSponsor = new();
        // 跨玩家减费 / 赠送“未来能量”的最近一次发起者
        public static readonly AsyncLocal<Player> CurrentCostSponsor = new();
        // 由 Power 给队友加格挡时的“提供者”（如希望灯塔），无卡牌来源时用此值
        public static readonly AsyncLocal<Player> CurrentBlockGiver = new();
        // 能量涌动：本次全队加能的施放者，仅在 ENERGY_SURGE 结算期间非空
        public static readonly AsyncLocal<Player> CurrentEnergySurgeSponsor = new();

        /// <summary>肉盾：InterceptPower.ModifyDamageMultiplicative 返回的倍数 (N+1)，用于在 AfterDamageReceived 里拆分「拦截部分」= totalDmg * (N)/(N+1)。</summary>
        public static decimal LastInterceptMultiplier = 1m;

        // ---------------------------------------------------------
        // 0. 捕获基础伤害：用于影子模拟计算
        // 精确挂钩到 CreatureCmd.Damage 的单体与多体“核心实现”重载：
        // A) Damage(PlayerChoiceContext, Creature, decimal, ValueProp, Creature? dealer, CardModel? cardSource)
        // B) Damage(PlayerChoiceContext, IEnumerable<Creature>, decimal, ValueProp, Creature? dealer, CardModel? cardSource)
        // ---------------------------------------------------------

        // ---------------------------------------------------------
        // 0. 捕获基础伤害与斩杀兜底 (Lethal Catch)
        // ---------------------------------------------------------

        // --- 多体版本 ---
        [HarmonyPatch(typeof(CreatureCmd), nameof(CreatureCmd.Damage), new Type[] { typeof(PlayerChoiceContext), typeof(IEnumerable<Creature>), typeof(decimal), typeof(ValueProp), typeof(Creature), typeof(CardModel) })]
        [HarmonyPrefix]
        public static void CaptureBaseDamage_Prefix_Multi(IEnumerable<Creature> targets, decimal amount, out Dictionary<Creature, int> __state)
        {
            CurrentBaseDamage.Value = (int)amount;
            __state = new Dictionary<Creature, int>();
            if (targets != null) {
                foreach (var t in targets) {
                    if (t != null) __state[t] = t.CurrentHp;
                }
            }
        }

        [HarmonyPatch(typeof(CreatureCmd), nameof(CreatureCmd.Damage), new Type[] { typeof(PlayerChoiceContext), typeof(IEnumerable<Creature>), typeof(decimal), typeof(ValueProp), typeof(Creature), typeof(CardModel) })]
        [HarmonyPostfix]
        public static void CaptureBaseDamage_Postfix_Multi(IEnumerable<Creature> targets, Creature dealer, decimal amount, Dictionary<Creature, int> __state)
        {
            if (targets == null || dealer == null || !dealer.IsPlayer) return;

            foreach (var target in targets)
            {
                if (target != null && __state != null && __state.TryGetValue(target, out int oldHp))
                {
                    int hpLost = oldHp - target.CurrentHp;
                    // 【斩杀兜底】：如果怪物死亡，游戏引擎会跳过 OnDamage，我们在这里强行没收伤害！
                    if (hpLost > 0 && target.CurrentHp <= 0)
                    {
                        MegaCrit.Sts2.Core.Logging.Log.Info($"[DPS][LethalCatch-Multi] target={target.Name} hpLost={hpLost}");
                        DPSLedger.Instance.ProcessPlayerAttack(target, dealer, (int)amount, 1, hpLost, respectSupportSplits: true);
                        var stats = DPSLedger.Instance.GetOrCreateStats(dealer.Player);
                        DPSLedger.Instance.NotifyGodotUI(stats.PlayerName);
                    }
                }
            }
        }

        // --- 单体版本 ---
        [HarmonyPatch(typeof(CreatureCmd), nameof(CreatureCmd.Damage), new Type[] { typeof(PlayerChoiceContext), typeof(Creature), typeof(decimal), typeof(ValueProp), typeof(Creature), typeof(CardModel) })]
        [HarmonyPrefix]
        public static void CaptureBaseDamage_Prefix_Single(Creature target, decimal amount, out int __state)
        {
            CurrentBaseDamage.Value = (int)amount;
            __state = target != null ? target.CurrentHp : 0;
        }

        [HarmonyPatch(typeof(CreatureCmd), nameof(CreatureCmd.Damage), new Type[] { typeof(PlayerChoiceContext), typeof(Creature), typeof(decimal), typeof(ValueProp), typeof(Creature), typeof(CardModel) })]
        [HarmonyPostfix]
        public static void CaptureBaseDamage_Postfix_Single(Creature target, Creature dealer, decimal amount, int __state)
        {
            if (target == null || dealer == null || !dealer.IsPlayer) return;
            
            int hpLost = __state - target.CurrentHp;
            // 【斩杀兜底】：如果怪物死亡，游戏引擎会跳过 OnDamage，我们在这里强行没收伤害！
            if (hpLost > 0 && target.CurrentHp <= 0)
            {
                MegaCrit.Sts2.Core.Logging.Log.Info($"[DPS][LethalCatch-Single] target={target.Name} hpLost={hpLost}");
                DPSLedger.Instance.ProcessPlayerAttack(target, dealer, (int)amount, 1, hpLost, respectSupportSplits: true);
                var stats = DPSLedger.Instance.GetOrCreateStats(dealer.Player);
                DPSLedger.Instance.NotifyGodotUI(stats.PlayerName);
            }
        }

        // ---------------------------------------------------------
        // 1. 统一伤害与破盾结算
        // ---------------------------------------------------------
        // 游戏签名: AfterDamageReceived(PlayerChoiceContext choiceContext, IRunState runState, CombatState? combatState, Creature target, DamageResult result, ValueProp props, Creature? dealer, CardModel? cardSource)
        [HarmonyPatch(typeof(Hook), nameof(Hook.AfterDamageReceived))]
        [HarmonyPostfix]
        public static void OnDamage(
            PlayerChoiceContext choiceContext,
            IRunState runState,
            CombatState? combatState,
            Creature target,
            DamageResult result,
            ValueProp props,
            Creature? dealer,
            CardModel? cardSource)
        {
            if (target == null) return;

            // 调试：打印本次伤害与格挡情况（不依赖 Creature 上的 Block 属性）
            MegaCrit.Sts2.Core.Logging.Log.Info(
                $"[DPS][OnDamage] target={target.Name} "
                + $"blocked={result.BlockedDamage} unblocked={result.UnblockedDamage} "
                + $"dealer={(dealer != null ? dealer.Name : "null")}");

            // 处理护盾：优先扣自保，再算辅助
            int blockConsumed = result.BlockedDamage;
            if (blockConsumed > 0 && target.IsPlayer)
            {
                var p = target.Player;
                DPSLedger.Instance.ProcessBlockConsumption(p, blockConsumed);
                // 护盾被消耗后，立刻把受击玩家的最新护盾/保护数据推到 UI
                var stats = DPSLedger.Instance.GetOrCreateStats(p);
                DPSLedger.Instance.NotifyGodotUI(stats.PlayerName);
            }

            // 分支 A：中毒伤害审计
            if (choiceContext is ThrowingPlayerChoiceContext && dealer == null &&
                props.HasFlag(ValueProp.Unblockable) && props.HasFlag(ValueProp.Unpowered) &&
                target.GetPower<PoisonPower>() != null)
            {
                int poisonDamage = result.UnblockedDamage;
                if (poisonDamage > 0 && target.CombatId.HasValue)
                {
                    DPSLedger.Instance.ProcessStatusEffectiveDamage(target.CombatId.Value, "poison", poisonDamage);
                    // 中毒伤害归属变更后，同步所有相关施加者的数据到 UI（此处简化为受害者所属玩家）
                    if (target.Player != null)
                    {
                        var stats = DPSLedger.Instance.GetOrCreateStats(target.Player);
                        DPSLedger.Instance.NotifyGodotUI(stats.PlayerName);
                    }
                }
                return;
            }

            // 分支 B：常规物理/技能伤害 + 被动来源（充能球 / 荆棘等）
            int baseDmgWithStr = CurrentBaseDamage.Value;

            // 1) 防守侧：怪物 → 玩家 / 宠物 的伤害
            if (dealer != null && !dealer.IsPlayer)
            {
                // 1.a 怪物直接打玩家：按怪物视角记“保护分”
                if (target.IsPlayer)
                {
                    DPSLedger.Instance.ProcessMonsterAttack(dealer, target, baseDmgWithStr, 1);
                }
                // 1.b 怪物优先打奥斯提 / 召唤物等宠物：
                // - 默认视作“主人自身的抵挡”（自保格挡）；
                // - 若该宠物是他人帮召（例如骸骨军团为队友召的奥斯提），则这部分抵挡视作“赞助者的保护”（SupportBlock）。
                else if (target.PetOwner != null && result.UnblockedDamage > 0)
                {
                    var owner = target.PetOwner;
                    int absorbed = result.UnblockedDamage;

                    // 尝试识别“帮召宠物”的赞助者：例如骸骨军团为队友召出的奥斯提
                    if (DPSLedger.Instance.TryGetPetSummonGift(target, out var sponsor, out var gift)
                        && sponsor != null && sponsor != owner)
                    {
                        // 把这段由奥斯提吃下的伤害视作赞助者对队友的保护
                        var sponsorStats = DPSLedger.Instance.GetOrCreateStats(sponsor);
                        sponsorStats.SupportBlock += absorbed;
                        DPSLedger.Instance.NotifyGodotUI(sponsorStats.PlayerName);
                    }
                    else
                    {
                        // 普通宠物 / 自己奥斯提：仍然视作主人的自保格挡
                        var ownerStats = DPSLedger.Instance.GetOrCreateStats(owner);
                        ownerStats.SelfBlock += absorbed;
                        DPSLedger.Instance.NotifyGodotUI(ownerStats.PlayerName);
                    }
                }
            }

            // 1.c 【肉盾拦截】游戏实现（见 STS2 源码）：CoveredPower 把队友受伤乘 0，不另对坦克造成一次伤害；
            // InterceptPower 仅在「怪物直接打坦克」时生效：坦克受到伤害 = 基础伤害 × (被掩护人数+1)。故拦截量 = 总伤害 × N/(N+1)。
            if (dealer != null && !dealer.IsPlayer && target.IsPlayer && target.GetPower<InterceptPower>() != null && target.Player != null)
            {
                int totalDmg = result.BlockedDamage + result.UnblockedDamage;
                if (totalDmg > 0 && LastInterceptMultiplier > 1m)
                {
                    decimal interceptPortion = (decimal)totalDmg * (LastInterceptMultiplier - 1m) / LastInterceptMultiplier;
                    int add = (int)Math.Round(interceptPortion, MidpointRounding.AwayFromZero);
                    if (add > 0)
                    {
                        var interceptStats = DPSLedger.Instance.GetOrCreateStats(target.Player);
                        interceptStats.InterceptedDamage += add;
                        DPSLedger.Instance.NotifyGodotUI(interceptStats.PlayerName);
                        Godot.GD.Print($"[DPS][肉盾拦截] 玩家 {target.Player.Character.Id.Entry} 本段承担(倍数={LastInterceptMultiplier:F0}): 拦截={add} 总伤害={totalDmg} | 本场拦截累计: {interceptStats.InterceptedDamage}");
                    }
                    LastInterceptMultiplier = 1m;
                }
            }

            // 2) 进攻侧：尝试解析“真正的攻击者”（玩家 / 召唤物主人）
            Player? attackerPlayer = null;
            Creature? attackerCreature = null;

            // 2.1 直连：dealer 本身就挂在某个玩家身上，或是一个有主人的召唤物
            if (dealer != null)
            {
                // 若 dealer 是召唤物，则通过 Ledger 映射到其主人
                var resolvedPlayer = DPSLedger.Instance.ResolveTrueOwnerFromCreature(dealer);
                if (resolvedPlayer != null)
                {
                    attackerCreature = dealer;
                    attackerPlayer = resolvedPlayer;
                }
            }
            else
            {
                // 2.2 通过 PlayerChoiceContext 追溯：
                // - Orb 场合：LastInvolvedModel 是某个 OrbModel，Owner 即为对应 Player；
                // - Power 场合：LastInvolvedModel 是某个 PowerModel，Owner.Player 即为对应 Player。
                var model = choiceContext?.LastInvolvedModel;

                if (model is OrbModel orb && orb.Owner != null)
                {
                    attackerPlayer = orb.Owner;
                    attackerCreature = orb.Owner.Creature;
                }
                else if (model is PowerModel power && power.Owner?.Player != null)
                {
                    attackerPlayer = power.Owner.Player;
                    attackerCreature = power.Owner;
                }

                // 2.3 兜底：如果还有 cardSource（少数特殊调用），用卡牌 Owner 兜底
                if (attackerPlayer == null && cardSource != null && cardSource.Owner != null)
                {
                    attackerPlayer = cardSource.Owner;
                    attackerCreature = cardSource.Owner.Creature;
                }
            }

            // 3) 实际记账：只对“玩家 → 怪物”的实打实伤害计入进攻分
            if (attackerPlayer != null && !target.IsPlayer)
            {
                // 优先使用真实的 Creature 作为攻击者；若其不是玩家本体（如宠物 / 奥斯提），
                // 则退回到玩家本体的 Creature，这样 ProcessPlayerAttack 中的 attacker.Player 一定非空。
                var attacker = attackerCreature;
                if (attacker == null || !attacker.IsPlayer)
                {
                    attacker = attackerPlayer.Creature;
                }

                if (attacker != null)
                {
                    // Powered Attack 的定义：带 Move 标记且不含 Unpowered 标记。
                    bool respectSupportSplits = props.HasFlag(ValueProp.Move) && !props.HasFlag(ValueProp.Unpowered);

                    // 先记录本次打在护盾上的伤害（如果有）：即时发放辅伤，并将直伤部分暂存在护盾池
                    if (result.BlockedDamage > 0)
                    {
                        DPSLedger.Instance.ProcessBlockedHit(target, attacker, baseDmgWithStr, 1, result.BlockedDamage, respectSupportSplits);
                    }

                    var sponsor = CurrentBorrowedAttackSponsor.Value;

                    // 情况 A：本次伤害来自“借刀杀人”类 Buff（如 TagTeam），全额作为施加者的辅伤
                    if (sponsor != null && sponsor != attackerPlayer && result.UnblockedDamage > 0)
                    {
                        var suppStats = DPSLedger.Instance.GetOrCreateStats(sponsor);
                        suppStats.SupportDamageDealt += result.UnblockedDamage;
                        DPSLedger.Instance.NotifyGodotUI(suppStats.PlayerName);

                        // 只劫持这一段伤害，防止影响后续
                        CurrentBorrowedAttackSponsor.Value = null;
                    }
                    else if (result.UnblockedDamage > 0)
                    {
                        // 情况 B：常规玩家攻击 / 充能球 / 荆棘 / 召唤物等，被视为攻击者本人的输出。
                        DPSLedger.Instance.ProcessPlayerAttack(target, attacker, baseDmgWithStr, 1, result.UnblockedDamage, respectSupportSplits);

                        // 若这次伤害来自“赠牌”（卡牌水印与持有者不同），则为赠送者记一次按 伤害/(费+1) 折算的辅伤
                        if (cardSource != null && cardSource.Owner != null)
                        {
                            DPSLedger.Instance.RegisterGiftDamage(cardSource, cardSource.Owner, result.UnblockedDamage);
                        }

                        // 若这是“别人帮你召唤的奥斯提 / 宠物”发起的出击伤害，为帮召者发放一次固定辅伤（gift）
                        if (dealer != null && dealer.IsPet && dealer.PetOwner != null)
                        {
                            if (DPSLedger.Instance.TryGetPetSummonGift(dealer, out var petSponsor, out var gift)
                                && petSponsor != null && petSponsor != dealer.PetOwner && gift > 0)
                            {
                                var petStats = DPSLedger.Instance.GetOrCreateStats(petSponsor);
                                petStats.SupportDamageDealt += gift;
                                DPSLedger.Instance.NotifyGodotUI(petStats.PlayerName);
                                MegaCrit.Sts2.Core.Logging.Log.Info($"[DPS][PetGift][Strike] pet={dealer.Name} owner={dealer.PetOwner.Character.Id.Entry} sponsor={petSponsor.Character.Id.Entry} gift={gift}");
                            }
                        }

                        var stats = DPSLedger.Instance.GetOrCreateStats(attackerPlayer);
                        // 玩家造成伤害后立刻刷新对应能量条（包括充能球 / 荆棘等被动来源）
                        DPSLedger.Instance.NotifyGodotUI(stats.PlayerName);
                    }

                    // 若本次攻击导致护盾从 >0 到 0（盾破），标记“由伤害导致护盾破碎”
                    if (result.WasBlockBroken)
                    {
                        DPSLedger.Instance.MarkBlockBrokenByDamage(target);
                    }
                }
            }
        }

        // ---------------------------------------------------------
        // 2. 状态监听：力量剥离排队点
        // 游戏: AfterPowerAmountChanged(CombatState combatState, PowerModel power, decimal amount, Creature? applier, CardModel? cardSource)
        // ---------------------------------------------------------
        [HarmonyPatch(typeof(Hook), nameof(Hook.AfterPowerAmountChanged))]
        [HarmonyPostfix]
        public static void OnPowerChanged(PowerModel power, decimal amount, Creature? applier)
        {
            Creature target = power.Owner;
            if (target == null) return;

            // 易伤药水等可能没有 Creature applier，此时用当前行动玩家作为施加者
            Player? ownerPlayer = applier?.Player ?? CurrentActionSource.Value;
            if (ownerPlayer == null) return;

            // 统一将各种 PowerId 映射到标准关键字（例如 "VULNERABLE_POWER" -> "vulnerable"）
            string rawId = power.Id.Entry.ToLower();
            string type = rawId;
            int delta = (int)amount;

            if (delta > 0)
            {
                // 易伤 / 虚弱：某些实现可能用 "vulnerable_power" 等命名，这里用 contains/startsWith 映射为统一 key
                if (rawId.Contains("vulnerable"))
                {
                    DPSLedger.Instance.TrackDebuff(target, "vulnerable", ownerPlayer, delta);
                    if (target.IsMonster)
                        Godot.GD.Print($"[DPS][Debug][Vulnerable+] target={target.Name} applier={ownerPlayer.Character.Id.Entry} delta={delta}");
                }
                else if (rawId.Contains("weak"))
                    DPSLedger.Instance.TrackDebuff(target, "weak", ownerPlayer, delta);
                
                // 【对齐】这里统一使用 "doom"，因为 Ledger 模块3 检查的是这个 Key
                if (rawId.Contains("poison"))
                    DPSLedger.Instance.TrackStatus(target, "poison", ownerPlayer, delta);
                else if (rawId.Contains("doom"))
                    DPSLedger.Instance.TrackStatus(target, "doom", ownerPlayer, delta);

                // 希望灯塔：记录/刷新持有者
                if (rawId.Contains("beacon_of_hope"))
                    DPSLedger.Instance.RegisterBeaconOwner(ownerPlayer);

                // Flanking / Knockdown：记录乘区增伤施加者
                if (rawId.Contains("flanking_power"))
                {
                    DPSLedger.Instance.RegisterMultiplierBuff(target, "flanking", ownerPlayer);
                    if (target.IsMonster)
                        Godot.GD.Print($"[DPS][Debug][Flanking+] target={target.Name} applier={ownerPlayer.Character.Id.Entry} delta={delta}");
                }
                else if (rawId.Contains("knockdown_power"))
                {
                    DPSLedger.Instance.RegisterMultiplierBuff(target, "knockdown", ownerPlayer);
                    if (target.IsMonster)
                        Godot.GD.Print($"[DPS][Debug][Knockdown+] target={target.Name} applier={ownerPlayer.Character.Id.Entry} delta={delta}");
                }

                // 摧残（Debilitate）：怪物身上的摧残施加者，用于易伤/虚弱边际贡献归属
                if (rawId.Contains("debilitate") && target.IsMonster)
                {
                    DPSLedger.Instance.RegisterDebilitateApplier(target, ownerPlayer);
                    Godot.GD.Print($"[DPS][Debug][Debilitate+] target={target.Name} applier={ownerPlayer.Character.Id.Entry} delta={delta}");
                }

                // 触媒（Accelerant）：按打出顺序登记持有者，用于中毒额外触发的对半分
                if (rawId.Contains("accelerant") && target.IsPlayer && target.Player != null)
                    DPSLedger.Instance.RegisterAccelerantHolder(target.Player, delta);

                if (rawId.Contains("strength") && target.IsPlayer && ownerPlayer != target.Player)
                    DPSLedger.Instance.TrackStrengthGift(ownerPlayer, target.Player, delta);
            }
            else if (delta < 0)
            {
                if (rawId.Contains("strength") && target.IsMonster)
                {
                    // 尖啸系临时减力（由 ShackleBaselineTracker 单独记分），不走旧的力量层拆分逻辑，避免重复记分
                    bool isShackleStyle =
                        rawId.Contains("piercing_wail")
                        || rawId.Contains("dark_shackles")
                        || rawId.Contains("crush_under")
                        || rawId.Contains("dying_star")
                        || rawId.Contains("enfeebling_touch")
                        || rawId.Contains("mangle")
                        || rawId.Contains("monarchs_gaze");

                    if (!isShackleStyle && ownerPlayer != null)
                        DPSLedger.Instance.TrackStrengthDebuff(target, ownerPlayer, Math.Abs(delta));
                }

                // 临时减力恢复：shackle / strength_down / temp_strength 等减力效果到期时，核销 FIFO 账本
                if (target.IsMonster &&
                    (rawId.Contains("shackle") || rawId.Contains("strength_down") || rawId.Contains("temp_strength")))
                {
                    DPSLedger.Instance.RemoveStrengthDebuffCredit(target, Math.Abs(delta));
                }

                if (rawId.Contains("beacon_of_hope"))
                    DPSLedger.Instance.UnregisterBeaconOwner(ownerPlayer);

                if (rawId.Contains("flanking_power"))
                {
                    DPSLedger.Instance.UnregisterMultiplierBuff(target, "flanking", ownerPlayer);
                    if (target.IsMonster)
                        Godot.GD.Print($"[DPS][Debug][Flanking-] target={target.Name} applier={ownerPlayer.Character.Id.Entry} delta={delta}");
                }
                else if (rawId.Contains("knockdown_power"))
                {
                    DPSLedger.Instance.UnregisterMultiplierBuff(target, "knockdown", ownerPlayer);
                    if (target.IsMonster)
                        Godot.GD.Print($"[DPS][Debug][Knockdown-] target={target.Name} applier={ownerPlayer.Character.Id.Entry} delta={delta}");
                }

                if (rawId.Contains("debilitate") && target.IsMonster)
                {
                    DPSLedger.Instance.UnregisterDebilitateApplier(target);
                    Godot.GD.Print($"[DPS][Debug][Debilitate-] target={target.Name} applier={ownerPlayer.Character.Id.Entry} delta={delta}");
                }

                if (rawId.Contains("accelerant") && target.IsPlayer && target.Player != null)
                    DPSLedger.Instance.UnregisterAccelerantHolder(target.Player, Math.Abs(delta));
            }
        }

        // ---------------------------------------------------------
        // 护盾破碎结算：AfterBlockBroken — 区分“被攻击打破”与“自然消散”
        // 游戏: AfterBlockBroken(CombatState combatState, Creature creature)
        // ---------------------------------------------------------
        [HarmonyPatch(typeof(Hook), nameof(Hook.AfterBlockBroken))]
        [HarmonyPostfix]
        public static void OnBlockBroken(CombatState combatState, Creature creature)
        {
            DPSLedger.Instance.HandleBlockBroken(creature);
        }

        // ---------------------------------------------------------
        // 3. 灾厄 (Doom) 斩杀审计
        // 游戏: CreatureCmd.KillWithoutCheckingWinCondition(Creature creature, bool force, int recursion = 0)
        // ---------------------------------------------------------
        [HarmonyPatch(typeof(CreatureCmd), "KillWithoutCheckingWinCondition", new Type[] { typeof(Creature), typeof(bool), typeof(int) })]
        [HarmonyPrefix]
        public static void Kill_Prefix(Creature creature, out int __state) => __state = creature.CurrentHp;

        [HarmonyPatch(typeof(CreatureCmd), "KillWithoutCheckingWinCondition", new Type[] { typeof(Creature), typeof(bool), typeof(int) })]
        [HarmonyPostfix]
        public static void Kill_Postfix(Creature creature, int __state)
        {
            int hpLost = __state - creature.CurrentHp;
            uint mId = DPSLedger.Instance.GetCombatIdSafe(creature);
            // 只要掉血且能查到真实ID，就塞给处理函数。如果它没中灾厄，处理函数内部会安全跳过。
            if (hpLost > 0 && mId != 0)
            {
                DPSLedger.Instance.ProcessStatusEffectiveDamage(mId, "doom", hpLost);
            }

            // 实验：怪物死亡时，总结本怪身上的 ShackleBaseline 效果
            MegaCrit.Sts2.Mods.DPS.ShackleBaselineTracker.Instance.OnMonsterDeath(creature);

            // 若死亡的是宠物 / 奥斯提等随从：
            if (creature.IsPet && creature.PetOwner != null)
            {
                var owner = creature.PetOwner;
                var ownerStats = DPSLedger.Instance.GetOrCreateStats(owner);

                // 1) 先按默认规则：视作主人自我抵挡 MaxHp
                ownerStats.SelfBlock += creature.MaxHp;

                // 2) 若这只宠物拥有“全队召唤赠礼”，则将其中一部分 gift 从主人转移给帮召者：
                //    - 帮召者获得 gift 点 SupportBlock
                //    - 主人 SelfBlock 再减去 gift（只保留“非协同”的那部分）
                if (DPSLedger.Instance.TryConsumePetSummonGift(creature, out var sponsor, out int gift)
                    && sponsor != null && gift > 0 && sponsor != owner)
                {
                    var sponsorStats = DPSLedger.Instance.GetOrCreateStats(sponsor);
                    sponsorStats.SupportBlock += gift;
                    ownerStats.SelfBlock -= gift;

                    DPSLedger.Instance.NotifyGodotUI(sponsorStats.PlayerName);
                    MegaCrit.Sts2.Core.Logging.Log.Info($"[DPS][PetGift][Death] pet={creature.Name} owner={owner.Character.Id.Entry} sponsor={sponsor.Character.Id.Entry} gift={gift}");
                }

                DPSLedger.Instance.NotifyGodotUI(ownerStats.PlayerName);
            }
        }

        // ---------------------------------------------------------
        // 4'. 铸造：Hook.AfterForge — 记录君王之剑铸造贡献（含锤子时间扩散）
        // 游戏: AfterForge(CombatState combatState, decimal amount, Player forger, AbstractModel? source)
        // ---------------------------------------------------------
        [HarmonyPatch(typeof(Hook), nameof(Hook.AfterForge))]
        [HarmonyPostfix]
        public static void AfterForge_Postfix(CombatState combatState, decimal amount, Player forger, AbstractModel? source)
        {
            try
            {
                if (amount <= 0m || forger == null)
                    return;

                int forgeInt = (int)amount;

                // 默认：铸造者本人是 sponsor；若是锤子时间扩散，则 sponsor 改为锤子持有者
                Player sponsor = forger;
                if (source is HammerTimePower hammer && hammer.Owner?.Player != null)
                    sponsor = hammer.Owner.Player;

                // forger 名下的所有君王之剑，都视为这次被 sponsor 铸造
                foreach (var card in forger.PlayerCombatState.AllCards.OfType<MegaCrit.Sts2.Core.Models.Cards.SovereignBlade>())
                {
                    DPSLedger.Instance.RecordSovereignForge(card, sponsor, forgeInt);
                }
            }
            catch (System.Exception ex)
            {
                Godot.GD.PrintErr($"[DPS][Forge] AfterForge hook failed: {ex}");
            }
        }

        // ---------------------------------------------------------
        // 4. 格挡获得
        // 游戏: AfterBlockGained(CombatState combatState, Creature creature, decimal amount, ValueProp props, CardModel? cardSource)
        // ---------------------------------------------------------
        [HarmonyPatch(typeof(Hook), nameof(Hook.AfterBlockGained))]
        [HarmonyPostfix]
        public static void OnBlockGained(CombatState combatState, Creature creature, decimal amount, ValueProp props, CardModel? cardSource)
        {
            if (creature?.IsPlayer != true || amount <= 0) return;
            Player receiver = creature.Player;
            // 有卡牌来源用卡牌拥有者；否则若为 Power 给队友的格挡（如希望灯塔）用 CurrentBlockGiver；否则算自己
            Player giver = cardSource?.Owner ?? CurrentBlockGiver.Value ?? receiver;
            DPSLedger.Instance.RecordBlockGained(giver, receiver, (int)amount);

            // SNEAKY：当其他玩家攻击敌人时，你获得 1/2 点格挡。
            // 逻辑：持有者（receiver）拿到的整点格挡全部计入 SelfBlock；
            //       触发这次格挡的攻击者（cardSource.Owner）额外获得 1 点 SupportBlock（不随等级增加）。
            if (cardSource != null 
                && cardSource.Owner != null 
                && cardSource.Owner != receiver 
                && cardSource.Type == CardType.Attack)
            {
                // 检查 receiver 是否拥有 SneakyPower
                var sneaky = receiver.Creature.GetPower<SneakyPower>();
                if (sneaky != null)
                {
                    // 1) receiver 的格挡按原逻辑已记为 SelfBlock（在 RecordBlockGained 中）
                    // 2) 攻击者额外获得 1 点 SupportBlock
                    var attacker = cardSource.Owner;
                    var attackerStats = DPSLedger.Instance.GetOrCreateStats(attacker);
                    attackerStats.SupportBlock += 1;
                    DPSLedger.Instance.NotifyGodotUI(attackerStats.PlayerName);
                    MegaCrit.Sts2.Core.Logging.Log.Info($"[DPS][Sneaky] holder={receiver.Character.Id.Entry} attacker={attacker.Character.Id.Entry} amount={amount}");
                }
            }

            // 若此次格挡来自“赠牌”（卡牌水印与持有者不同），为赠送者按 格挡/(费+1) 记一次辅伤（SupportBlock）
            if (cardSource != null && receiver != null)
            {
                DPSLedger.Instance.RegisterGiftBlock(cardSource, receiver, (int)amount);
            }
            // 格挡获得后，同步施放者的护盾与保护分
            var stats = DPSLedger.Instance.GetOrCreateStats(giver);
            DPSLedger.Instance.NotifyGodotUI(stats.PlayerName);
        }

        // ---------------------------------------------------------
        // 5. 资源审计：衍生牌与能量核销
        // 游戏: BeforeCardPlayed(CombatState combatState, PlayerChoiceContext choiceContext, CardPlay cardPlay)
        // ---------------------------------------------------------
        [HarmonyPatch(typeof(Hook), nameof(Hook.BeforeCardPlayed))]
        [HarmonyPrefix]
        public static void CaptureSource_Prefix(CardPlay cardPlay)
        {
            if (cardPlay?.Card != null) 
                CurrentActionSource.Value = DPSLedger.Instance.GetCardTrueCreator(cardPlay.Card);

            // 出牌前记录本次行动的“发起者”，供后续跨玩家减费判定使用
            if (cardPlay?.Card?.Owner != null)
                CurrentCostSponsor.Value = cardPlay.Card.Owner;

            // 能量涌动：若本次打出的牌是 EnergySurge，则记录本次全队加能的 sponsor
            try
            {
                if (cardPlay?.Card is MegaCrit.Sts2.Core.Models.Cards.EnergySurge && cardPlay.Card.Owner != null)
                {
                    CurrentEnergySurgeSponsor.Value = cardPlay.Card.Owner;
                    MegaCrit.Sts2.Core.Logging.Log.Info($"[DPS][EnergySurge] sponsor={cardPlay.Card.Owner.Character.Id.Entry} started");
                }
            }
            catch (System.Exception ex)
            {
                Godot.GD.PrintErr($"[DPS][EnergySurge] CaptureSource_Prefix failed: {ex}");
            }
        }

        [HarmonyPatch(typeof(Hook), nameof(Hook.AfterCardPlayed))]
        [HarmonyPostfix]
        public static void CaptureSource_Postfix(CombatState combatState, PlayerChoiceContext choiceContext, CardPlay cardPlay)
        {
            try
            {
                // 打牌后：记录这张牌对三条能量条的实际影响（仅限有 Owner 的玩家牌）
                if (cardPlay?.Card != null && cardPlay.Card.Owner != null)
                {
                    var player = cardPlay.Card.Owner;
                    var stats = DPSLedger.Instance.GetOrCreateStats(player);

                    // 使用当前最新数值作为 “After”，并从内部缓存中读出 “Before” 近似
                    // 为避免过重缓存，只打印当前总值与本帧 Delta（通过内部时长加权日志推断 Delta）
                    int totalPlayers = combatState != null
                        ? Math.Max(1, combatState.Players.Count(p => p != null))
                        : 1;

                    decimal offAfter = stats.GetDamageScore();
                    decimal defAfter = stats.GetProtectionScore(totalPlayers);
                    decimal supAfter = stats.GetSupportScore();

                    Godot.GD.Print(
                        $"[DPS-Debug][CardImpact] player={player.Character.Id.Entry} card={cardPlay.Card.Id.Entry} " +
                        $"Offense={offAfter:F0} Defense={defAfter:F0} Support={supAfter:F0}");

                    // 实验：若是尖啸系减力牌，登记一次 ShackleBaseline 事件（仅日志，不改评分）
                    try
                    {
                        var cardId = cardPlay.Card.Id.Entry;
                        int strengthLoss = 0;
                        if (cardPlay.Card.DynamicVars != null && cardPlay.Card.DynamicVars.ContainsKey("StrengthLoss"))
                        {
                            var dyn = cardPlay.Card.DynamicVars["StrengthLoss"];
                            strengthLoss = (int)dyn.BaseValue;
                        }

                        if (strengthLoss > 0)
                        {
                            // 单体卡：使用原 Target
                            if (cardPlay.Target != null)
                            {
                                MegaCrit.Sts2.Mods.DPS.ShackleBaselineTracker.Instance.RegisterShackleApplication(
                                    cardId,
                                    player,
                                    cardPlay.Target,
                                    strengthLoss
                                );
                            }
                            // 群体卡（如 PIERCING_WAIL, CRUSH_UNDER 等）：对场上每个怪登记一次
                            else if (combatState != null)
                            {
                                foreach (var enemy in combatState.Enemies)
                                {
                                    if (enemy == null) continue;
                                    MegaCrit.Sts2.Mods.DPS.ShackleBaselineTracker.Instance.RegisterShackleApplication(
                                        cardId,
                                        player,
                                        enemy,
                                        strengthLoss
                                    );
                                }
                            }
                        }
                    }
                    catch (System.Exception ex)
                    {
                        Godot.GD.PrintErr($"[DPS-Experiment][Shackle] Register failed: {ex}");
                    }
                }

                // 若这张牌是由某个玩家“帮你抽上的”，在打出时记一次有效策应
                if (cardPlay?.Card != null)
                {
                    DPSLedger.Instance.TryConsumeDrawSponsor(cardPlay.Card);
                }
            }
            catch (System.Exception ex)
            {
                Godot.GD.PrintErr($"[DPS][DrawGift] AfterCardPlayed hook failed: {ex}");
            }
            finally
            {
                CurrentActionSource.Value = null;
                // 能量涌动牌结算完毕后，清理 sponsor 标记，避免误记其他来源的能量
                if (CurrentEnergySurgeSponsor.Value != null)
                    CurrentEnergySurgeSponsor.Value = null;
                // 每张牌打出后由主机广播当前 DPS 数据，客户端与主机数据保持一致
                DPSLedger.Instance.BroadcastTurnSync();
            }
        }

        // 游戏: AfterCardGeneratedForCombat(CombatState combatState, CardModel card, bool addedByPlayer)
        [HarmonyPatch(typeof(Hook), nameof(Hook.AfterCardGeneratedForCombat))]
        [HarmonyPostfix]
        public static void OnCardGeneratedForCombat(CombatState combatState, CardModel card, bool addedByPlayer)
        {
            if (card != null && addedByPlayer && CurrentActionSource.Value != null)
                DPSLedger.Instance.WatermarkCard(card, CurrentActionSource.Value);
        }

        // 游戏: AfterCardDrawn(CombatState combatState, PlayerChoiceContext choiceContext, CardModel card, bool fromHandDraw)
        [HarmonyPatch(typeof(Hook), nameof(Hook.AfterCardDrawn))]
        [HarmonyPostfix]
        public static void OnCardDrawn(CombatState combatState, PlayerChoiceContext choiceContext, CardModel card, bool fromHandDraw)
        {
            if (card?.Owner == null) return;

            var receiver = card.Owner;
            var sponsor = CurrentActionSource.Value;

            // 若存在“行动发起者”且发起者 != 抽牌者，则这是一次跨玩家辅助抽牌
            if (sponsor != null && sponsor != receiver)
            {
                var stats = DPSLedger.Instance.GetOrCreateStats(sponsor);
                stats.TotalCardsDrawnForTeam++;
                DPSLedger.Instance.NotifyGodotUI(stats.PlayerName);

                // 记录这张牌的策应来源，便于后续在打出时识别“有效策应”
                DPSLedger.Instance.RegisterDrawSponsor(card, sponsor, receiver);
            }

            // 若这张牌本身是“赠牌”（WatermarkCard 过），则为赠送者按 抽到的额外牌数/(费+1) 记一次策应分
            // 这里额外抽到的牌数暂定为 1（单次 AfterCardDrawn 事件）
            DPSLedger.Instance.RegisterGiftDraw(card, receiver, 1);
        }

        // 游戏: PlayerCombatState.LoseEnergy(decimal amount)
        [HarmonyPatch(typeof(PlayerCombatState), nameof(PlayerCombatState.LoseEnergy))]
        [HarmonyPrefix]
        public static void OnEnergyLosing(PlayerCombatState __instance, decimal amount)
        {
            Player p = (Player)HarmonyLib.AccessTools.Field(typeof(PlayerCombatState), "_player").GetValue(__instance);
            if (p != null && amount > 0)
            {
                DPSLedger.Instance.ProcessEnergyConsumption(p, (int)amount);
                var stats = DPSLedger.Instance.GetOrCreateStats(p);
                DPSLedger.Instance.NotifyGodotUI(stats.PlayerName);
            }
        }

        // 游戏: PlayerCmd.GainEnergy(decimal amount, Player player)
        // 注意：这是资源获得入口（包括 Energy Surge / Huddle Up 等群体加能量），
        // 此处我们只关心“跨玩家赠能”，即发起者 != 接收者 的场景。
        [HarmonyPatch(typeof(PlayerCmd), nameof(PlayerCmd.GainEnergy))]
        [HarmonyPostfix]
        public static void OnEnergyGained(decimal amount, Player player)
        {
            try
            {
                if (amount <= 0m || player == null)
                    return;

                var receiver = player;
                var sponsor = CurrentActionSource.Value ?? CurrentEnergySurgeSponsor.Value;

                // 只有存在“发起者”，且发起者 != 接收者时，才视作一次跨玩家能量辅助
                if (sponsor == null || sponsor == receiver)
                    return;

                var stats = DPSLedger.Instance.GetOrCreateStats(sponsor);
                // 按之前约定：1 点辅助能量 = 1 贡献点
                stats.EffectiveEnergyProvided += (int)amount;
                DPSLedger.Instance.NotifyGodotUI(stats.PlayerName);
                MegaCrit.Sts2.Core.Logging.Log.Info($"[DPS][EnergyGift] sponsor={sponsor.Character.Id.Entry} receiver={receiver.Character.Id.Entry} amount={amount}");
            }
            catch (System.Exception ex)
            {
                Godot.GD.PrintErr($"[DPS][EnergyAssist] Failed to audit GainEnergy: {ex}");
            }
        }

        // ---------------------------------------------------------
        // 6. 流程管理：MVP 归档
        // 游戏: BeforeCombatStart(IRunState runState, CombatState? combatState)
        // ---------------------------------------------------------
        [HarmonyPatch(typeof(Hook), nameof(Hook.BeforeCombatStart))]
        [HarmonyPostfix]
        public static void Start(IRunState runState, CombatState? combatState)
        {
            // 根据当前房间类型设置环境权重：普通 1.0 / 精英 1.05 / Boss 1.1
            try
            {
                var room = runState?.CurrentRoom as MegaCrit.Sts2.Core.Rooms.CombatRoom;
                if (room != null)
                {
                    var rt = room.RoomType;
                    decimal w = 1.0m;
                    string roomLabel = "Normal";
                    if (rt == MegaCrit.Sts2.Core.Rooms.RoomType.Elite)
                    {
                        w = 1.05m;
                        roomLabel = "Elite";
                    }
                    else if (rt == MegaCrit.Sts2.Core.Rooms.RoomType.Boss)
                    {
                        w = 1.1m;
                        roomLabel = "Boss";
                    }
                    MegaCrit.Sts2.Mods.DPS.DPSLedger.Instance.SetEnvironmentWeight(w);
                    Godot.GD.Print($"[DPS-Debug][Hook] BeforeCombatStart 房间类型={roomLabel} 环境权重={w}");
                }
                else
                    Godot.GD.Print("[DPS-Debug][Hook] BeforeCombatStart CurrentRoom 非 CombatRoom 或为 null，未设置环境权重（沿用上次）");
            }
            catch (System.Exception ex)
            {
                Godot.GD.PrintErr($"[DPS-Debug][Hook] BeforeCombatStart 设置环境权重异常: {ex.Message}");
            }

            DPSLedger.Instance.OnCombatStart(combatState);
        }

        // 游戏: BeforeSideTurnStart(CombatState combatState, CombatSide side) — 回合开始前钩子
        [HarmonyPatch(typeof(Hook), nameof(Hook.BeforeSideTurnStart))]
        [HarmonyPostfix]
        public static void TurnStart(CombatState combatState, CombatSide side)
        {
            // 每个回合开始时，打印当前所有玩家与敌人的力量/敏捷，便于调试各种临时 buff 对后续伤害/庇护分的影响
            try
            {
                if (combatState != null)
                {
                    foreach (var p in combatState.Players)
                    {
                        if (p?.Creature == null) continue;
                        int str = p.Creature.GetPower<StrengthPower>()?.Amount ?? 0;
                        int dex = p.Creature.GetPower<DexterityPower>()?.Amount ?? 0;
                        Godot.GD.Print($"[DPS-Turn][PlayerStats] side={side} player={p.Character.Id.Entry} STR={str} DEX={dex}");
                    }

                    foreach (var m in combatState.Enemies)
                    {
                        if (m == null) continue;
                        int str = m.GetPower<StrengthPower>()?.Amount ?? 0;
                        Godot.GD.Print($"[DPS-Turn][EnemyStats] side={side} enemy={m.Name} STR={str}");
                    }
                }
            }
            catch { }

            if (side == CombatSide.Enemy && combatState != null)
            {
                // 敌方回合开始时，对当前意图做一次基线 vs 实际伤害采样（只打实验日志）
                MegaCrit.Sts2.Mods.DPS.ShackleBaselineTracker.Instance.SampleEnemyIntents(combatState);
            }

            if (side == CombatSide.Player)
            {
                DPSLedger.Instance.ClearBlocksAtTurnEnd();
                DPSLedger.Instance.ResetPoisonTickPhase();
                // 以“己方回合开始次数”作为 CurrentTurn 的近似定义（由 Ledger 内部维护计数）
                try
                {
                    // 使用静态计数器避免依赖 CombatState 字段
                    _playerTurnIndex++;
                    DPSLedger.Instance.SetCurrentTurn(_playerTurnIndex);
                }
                catch { }
            }
        }

        // 游戏: AfterTurnEnd(CombatState combatState, CombatSide side)
        [HarmonyPatch(typeof(Hook), nameof(Hook.AfterTurnEnd))]
        [HarmonyPostfix]
        public static void TurnEnd(CombatState combatState, CombatSide side)
        {
            // 1. 怪物侧结束时，驱动怪物身上的状态自然衰减（毒 / 易伤 / 灾厄等）
            foreach (var c in combatState.GetCreaturesOnSide(side))
            {
                if (c.IsMonster)
                    DPSLedger.Instance.OnMonsterTurnEnd(c);
            }

            // 2. 仅在“敌方回合”结束时，统一刷新所有玩家 UI，
            //    这样庇护条会在怪攻击完一轮后一起跳，而不是每一下都跳。
            if (side == CombatSide.Enemy)
            {
                foreach (var player in combatState.Players)
                {
                    if (player == null) continue;

                    var stats = DPSLedger.Instance.GetOrCreateStats(player);
                    DPSLedger.Instance.NotifyGodotUI(stats.PlayerName);
                }
            }
        }

        // 游戏: AfterCombatVictory(IRunState runState, CombatState? combatState, CombatRoom room)
        [HarmonyPatch(typeof(Hook), nameof(Hook.AfterCombatVictory))]
        [HarmonyPostfix]
        public static void Victory(IRunState runState)
        {
            DPSLedger.Instance.OnCombatVictory();
        }

        // ---------------------------------------------------------
        // 联机同步（Piggyback 方案）：使用 ReactionMessage 传输 JSON，不再声明自定义 INetMessage
        // 游戏: RunManager.InitializeShared(INetGameService netService, PeerInputSynchronizer, bool, DateTimeOffset?, long, long, long)
        // ---------------------------------------------------------
        [HarmonyPatch(typeof(RunManager), "InitializeShared", new Type[]
        {
            typeof(INetGameService), typeof(PeerInputSynchronizer), typeof(bool),
            typeof(DateTimeOffset?), typeof(long), typeof(long), typeof(long)
        })]
        [HarmonyPostfix]
        public static void OnRunManagerInitializeShared(
            INetGameService netService,
            PeerInputSynchronizer _,
            bool __,
            DateTimeOffset? ___,
            long seed1,
            long seed2,
            long seed3)
        {
            // 设置 Host 判定与广播委托，但内部实现改为 ReactionMessage piggyback
            MultiplayerBridge.IsHost = () => RunManager.Instance.NetService.Type == NetGameType.Host;
            MultiplayerBridge.SendToAll = (json, isFinal) =>
            {
                DpsNetPiggyback.SendJson(json, isFinal);
            };

            // 在所有客户端上注册 ReactionMessage 处理逻辑
            netService.RegisterMessageHandler<MegaCrit.Sts2.Core.Multiplayer.Messages.Game.Flavor.ReactionMessage>(DpsNetPiggyback.OnReactionMessageReceived);

            // 使用初始化参数中的种子之一作为 RunKey，用于区分不同 run 的总局 rting 账本。
            try
            {
                // 这里选择 seed2 作为 run 的区分键；只要不同 run 的该值不同即可。
                MegaCrit.Sts2.Mods.DPS.DPSLedger.Instance.SetCurrentRunKey(seed2);
                Godot.GD.Print($"[DPS-Rting][Hook] InitializeShared 设置当前 RunKey={seed2}");
            }
            catch (System.Exception ex)
            {
                Godot.GD.PrintErr($"[DPS-Rting][Hook] InitializeShared 设置 RunKey 失败: {ex.Message}");
            }
        }

        // ---------------------------------------------------------
        // 7. “双打组合”(TagTeam) 等借刀杀人 Buff：把额外攻击视作施加者的辅伤
        // ---------------------------------------------------------
        [HarmonyPatch(typeof(MegaCrit.Sts2.Core.Models.Powers.TagTeamPower), nameof(MegaCrit.Sts2.Core.Models.Powers.TagTeamPower.ModifyCardPlayCount))]
        [HarmonyPostfix]
        public static void TagTeam_ModifyCardPlayCount_Postfix(
            MegaCrit.Sts2.Core.Models.Powers.TagTeamPower __instance,
            CardModel card,
            Creature? target,
            int playCount,
            ref int __result)
        {
            // 仅当：
            // - 额外增加了出牌次数；
            // - 这是一张攻击牌；
            // - 目标正是挂着 TagTeam 的那只怪；
            // - 当前出牌者不是 TagTeam 的施加者本体；
            if (__result > playCount &&
                card.Type == CardType.Attack &&
                target == __instance.Owner &&
                card.Owner != null &&
                card.Owner.Creature != __instance.Applier)
            {
                // 将本次额外攻击视作“施加者的辅伤”
                if (__instance.Applier?.Player != null)
                {
                    CurrentBorrowedAttackSponsor.Value = __instance.Applier.Player;
                }
            }
        }

        [HarmonyPatch(typeof(MegaCrit.Sts2.Core.Models.Powers.TagTeamPower), nameof(MegaCrit.Sts2.Core.Models.Powers.TagTeamPower.AfterModifyingCardPlayCount))]
        [HarmonyPostfix]
        public static void TagTeam_AfterModifyingCardPlayCount_Postfix()
        {
            // 一旦 TagTeam 的“额外攻击机会”消耗完，就清理赞助者标记，避免污染后续攻击
            CurrentBorrowedAttackSponsor.Value = null;
        }

        // ---------------------------------------------------------
        // 9. 召唤物归属：当某个 Creature 获得 MinionPower 时，将其视作召唤物并绑定到当前行动玩家
        // ---------------------------------------------------------
        // 统一从 PowerCmd.Apply(PowerModel power, Creature target, ...) 入口拦截，
        // 只对 MinionPower 生效，避免直接 Patch 不存在的 MinionPower.AfterApplied 导致报错。
        [HarmonyPatch(typeof(PowerCmd), nameof(PowerCmd.Apply), new Type[]
        {
            typeof(PowerModel), typeof(Creature), typeof(decimal), typeof(Creature), typeof(CardModel), typeof(bool)
        })]
        [HarmonyPostfix]
        public static void MinionPower_Apply_Postfix(
            PowerModel power,
            Creature target,
            decimal amount,
            Creature? applier,
            CardModel? cardSource,
            bool silent)
        {
            try
            {
                if (power is not MegaCrit.Sts2.Core.Models.Powers.MinionPower || target == null)
                    return;

                // 解析“召唤者”：优先使用当前出牌/动作的玩家，其次使用 applier.Player
                var sponsor = CurrentActionSource.Value ?? CurrentCostSponsor.Value ?? applier?.Player;
                if (sponsor == null)
                    sponsor = target.Player;

                if (sponsor == null)
                    return;

                DPSLedger.Instance.RegisterMinionOwner(target, sponsor);

                // 若这是一次“全队召唤”式的宠物生成（赞助者 != 宠物主人），
                // 则为这只宠物登记一份固定的召唤赠礼（目前按照设计统一记为 6）。
                if (target.IsPet && target.PetOwner != null && sponsor != target.PetOwner)
                {
                    DPSLedger.Instance.RegisterPetSummonGift(target, sponsor, 6);
                }
            }
            catch (System.Exception ex)
            {
                Godot.GD.PrintErr($"[DPS][Minion] Failed to bind minion owner via PowerCmd.Apply: {ex}");
            }
        }

        // ---------------------------------------------------------
        // 10. 希望灯塔等：由 Power 给队友加格挡时无 cardSource，需在 Power 内设置 CurrentBlockGiver
        // ---------------------------------------------------------
        [HarmonyPatch(typeof(BeaconOfHopePower), nameof(PowerModel.AfterBlockGained), new Type[] { typeof(Creature), typeof(decimal), typeof(ValueProp), typeof(CardModel) })]
        [HarmonyPrefix]
        public static void BeaconOfHope_AfterBlockGained_Prefix(BeaconOfHopePower __instance)
        {
            if (__instance?.Owner?.Player != null)
                CurrentBlockGiver.Value = __instance.Owner.Player;
        }

        [HarmonyPatch(typeof(BeaconOfHopePower), nameof(PowerModel.AfterBlockGained), new Type[] { typeof(Creature), typeof(decimal), typeof(ValueProp), typeof(CardModel) })]
        [HarmonyPostfix]
        public static void BeaconOfHope_AfterBlockGained_Postfix()
        {
            CurrentBlockGiver.Value = null;
        }

        // ---------------------------------------------------------
        // 8. 跨玩家减费“一次性买断”：例如 Warp Space 等给队友洗入减费牌
        // ---------------------------------------------------------
        // 关键点：所有“这回合免费 / 本战斗免费”的效果，都走 CardModel.SetToFreeThisTurn/SetToFreeThisCombat，
        // 且在该方法被调用时，CardModel.Owner 已经指向未来的持有者。
        // 因此我们只需要比较“当前行动发起者（CurrentCostSponsor）”与“卡牌 Owner”是否不同即可。

        [HarmonyPatch(typeof(CardModel), nameof(CardModel.SetToFreeThisTurn))]
        [HarmonyPostfix]
        public static void CardModel_SetToFreeThisTurn_Postfix(CardModel __instance)
        {
            try
            {
                var sponsor = CurrentCostSponsor.Value;
                var target = __instance.Owner;

                if (sponsor == null || target == null)
                    return;

                // 只有当发起者和最终持有者不是同一个玩家时，才视作“跨玩家减费”
                if (sponsor == target)
                    return;

                var stats = DPSLedger.Instance.GetOrCreateStats(sponsor);
                // 一次性买断：无论具体减了多少费，统一算作赠送 1 点能量
                stats.EffectiveEnergyProvided += 1;
                DPSLedger.Instance.NotifyGodotUI(stats.PlayerName);
            }
            catch (System.Exception ex)
            {
                // 严格防御：任何异常都只打印，不影响游戏流程
                Godot.GD.PrintErr($"[DPS][CostAssist] Failed to handle SetToFreeThisTurn for card {__instance?.Id.Entry}: {ex}");
            }
        }

        [HarmonyPatch(typeof(CardModel), nameof(CardModel.SetToFreeThisCombat))]
        [HarmonyPostfix]
        public static void CardModel_SetToFreeThisCombat_Postfix(CardModel __instance)
        {
            try
            {
                var sponsor = CurrentCostSponsor.Value;
                var target = __instance.Owner;

                if (sponsor == null || target == null)
                    return;

                if (sponsor == target)
                    return;

                var stats = DPSLedger.Instance.GetOrCreateStats(sponsor);
                stats.EffectiveEnergyProvided += 1;
                DPSLedger.Instance.NotifyGodotUI(stats.PlayerName);
            }
            catch (System.Exception ex)
            {
                Godot.GD.PrintErr($"[DPS][CostAssist] Failed to handle SetToFreeThisCombat for card {__instance?.Id.Entry}: {ex}");
            }
        }
    }

    /// <summary>捕获 InterceptPower 的伤害倍数 (N+1)，供 OnDamage 里计算拦截量 = 总伤害×N/(N+1)。</summary>
    [HarmonyPatch(typeof(MegaCrit.Sts2.Core.Models.Powers.InterceptPower), nameof(MegaCrit.Sts2.Core.Models.Powers.InterceptPower.ModifyDamageMultiplicative))]
    public static class InterceptPowerMultiplierCapture
    {
        [HarmonyPostfix]
        public static void Postfix(MegaCrit.Sts2.Core.Models.Powers.InterceptPower __instance, Creature? target, decimal __result)
        {
            if (__instance?.Owner == null) return;
            if (target == __instance.Owner && __result > 1m)
                HookPatches.LastInterceptMultiplier = __result;
            else
                HookPatches.LastInterceptMultiplier = 1m;
        }
    }
}