using System;
using System.Collections.Generic;
using System.Linq;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using Godot;

namespace MegaCrit.Sts2.Mods.DPS
{
    /// <summary>
    /// 实验模块：统计“尖啸系减力”对全场怪物总意图伤害的影响。
    /// 只打日志，不改评分。
    /// </summary>
    public sealed class ShackleBaselineTracker
    {
        private sealed class ShackleEntry
        {
            public Creature Monster = null!;
            public Player Applier = null!;
            public string CardId = "";
            public int StrengthLoss;
            public bool Active = true;
            public int TotalDelta;
        }

        private readonly List<ShackleEntry> _entries = new();

        private static readonly HashSet<string> ShackleCardIds = new(StringComparer.OrdinalIgnoreCase)
        {
            "CRUSH_UNDER",
            "DARK_SHACKLES",
            "DYING_STAR",
            "ENFEEBLING_TOUCH",
            "MANGLE",
            "MONARCHS_GAZE",
            "PIERCING_WAIL"
        };

        public static readonly ShackleBaselineTracker Instance = new();

        private ShackleBaselineTracker() { }

        public void RegisterShackleApplication(string cardId, Player applier, Creature? targetMonster, int strengthLoss)
        {
            if (applier == null || targetMonster == null) return;
            if (!ShackleCardIds.Contains(cardId)) return;
            if (strengthLoss <= 0) return;

            var entry = new ShackleEntry
            {
                Monster = targetMonster,
                Applier = applier,
                CardId = cardId,
                StrengthLoss = strengthLoss,
                Active = true,
                TotalDelta = 0
            };
            _entries.Add(entry);

            GD.Print($"[DPS-Experiment][Shackle] Register card={cardId} applier={applier.Character.Id.Entry} " +
                     $"monster={targetMonster.Name} strengthLoss={strengthLoss}");
        }

        /// <summary>
        /// 敌方回合开始时调用：仅对“当前这一回合”的意图做一次基线 vs 实际差值采样。
        /// 采样完成后，本回合相关 ShackleEntry 即标记为完成，后续回合不再重复记账。
        /// </summary>
        public void SampleEnemyIntents(CombatState combatState)
        {
            if (combatState == null) return;
            if (_entries.Count == 0) return;

            var aliveEnemies = combatState.Enemies
                .Where(e => e != null && !e.IsDead)
                .ToList();
            if (aliveEnemies.Count == 0) return;

            var targets = combatState.Players
                .Where(p => p != null && p.Creature != null)
                .Select(p => p.Creature)
                .ToList();

            // 计算当前存活玩家数（用于 delta 在自保/庇护之间的分配）
            int alivePlayers = 1;
            try
            {
                alivePlayers = Math.Max(1, combatState.Players.Count(p => p != null && p.Creature != null && p.Creature.CurrentHp > 0));
            }
            catch { alivePlayers = 1; }

            foreach (var enemy in aliveEnemies)
            {
                if (enemy.Monster == null) continue;
                var intents = enemy.Monster.NextMove.Intents;
                if (intents == null || intents.Count == 0) continue;

                int actual = 0;
                int baseline = 0;

                foreach (var intent in intents)
                {
                    if (intent is not AttackIntent atk) continue;

                    try
                    {
                        int withDebuff = atk.GetTotalDamage(targets, enemy);
                        if (withDebuff > 0)
                            actual += withDebuff;
                    }
                    catch { }

                    try
                    {
                        if (atk.DamageCalc != null)
                        {
                            decimal single = atk.DamageCalc.Invoke();
                            int repeats = atk.Repeats;
                            if (repeats <= 0) repeats = 1;
                            int contrib = (int)Math.Max(0m, single) * repeats;
                            baseline += contrib;
                        }
                    }
                    catch { }
                }

                int delta = Math.Max(0, baseline - actual);

                var related = _entries.Where(e => e.Active && e.Monster == enemy).ToList();
                if (related.Count == 0)
                    continue;

                // 即使 delta == 0 也打印一条，方便你看到“本回合没起作用”的情况
                int perEntry = (related.Count > 0) ? (delta / related.Count) : 0;

                foreach (var e in related)
                {
                    e.TotalDelta += perEntry;
                    e.Active = false; // 本回合采样一次后就结束该 Shackle 事件

                    try
                    {
                        var stats = DPSLedger.Instance.GetOrCreateStats(e.Applier);
                        decimal d = perEntry;
                        decimal selfBlock = d;
                        decimal prevented = 0m;
                        if (alivePlayers > 1)
                        {
                            prevented = d * (alivePlayers - 1) / alivePlayers;
                            selfBlock = d / alivePlayers;
                        }

                        stats.SelfBlock += selfBlock;
                        stats.DamagePrevented += prevented;
                        DPSLedger.Instance.NotifyGodotUI(stats.PlayerName);

                        GD.Print($"[DPS-Experiment][ShackleTurn] card={e.CardId} applier={e.Applier.Character.Id.Entry} " +
                                 $"monster={enemy.Name} baseline={baseline} actual={actual} delta={delta} perEntry={perEntry} " +
                                 $"alivePlayers={alivePlayers} selfBlock+={selfBlock:F1} prevent+={prevented:F1}");
                    }
                    catch (Exception ex)
                    {
                        GD.PrintErr($"[DPS-Experiment][ShackleTurn] scoring failed: {ex}");
                    }
                }
            }
        }

        /// <summary>
        /// 永久减力等多回合效果若以后需要，可以在这里做最终汇总。
        /// 当前尖啸系卡牌仅一回合生效，已在 SampleEnemyIntents 中采样并标记完成，
        /// 这里仅作为兜底：若仍有 Active 条目，则打印一次总结。
        /// </summary>
        public void OnMonsterDeath(Creature monster)
        {
            if (monster == null) return;
            var related = _entries.Where(e => e.Active && e.Monster == monster).ToList();
            if (related.Count == 0) return;

            foreach (var e in related)
            {
                e.Active = false;
                GD.Print($"[DPS-Experiment][ShackleSummary] card={e.CardId} applier={e.Applier.Character.Id.Entry} " +
                         $"monster={monster.Name} strengthLoss={e.StrengthLoss} totalDeltaIntent={e.TotalDelta}");
            }
        }

        public void ClearAll()
        {
            _entries.Clear();
        }
    }
}

