using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.IO;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Logging;
using Godot;

namespace MegaCrit.Sts2.Mods.DPS
{
    // ==========================================
    // 基础数据模型
    // ==========================================
    public class DebuffStack { public Player Applier; public int Amount; }
    public class StatusLayer { public Player Provider; public int Stacks; }
    public class BlockLayer { public Player Provider; public int Amount; public bool IsSelf; }
    public class ResourceGift { public Player Provider; public int Amount; }

        public class PlayerStatsData
    {
        public string PlayerName = "";
        public string DisplayName = "";
        public string ClassId = "";
        
        // 1. 物理与辅助输出
        public decimal DirectDamageDealt;
        public decimal SupportDamageDealt; 
        
        // 2. 状态输出
        public int NominalPoisonStacks;
        public int EffectivePoisonDamage;
        public int NominalDoomStacks;
        public int EffectiveDoomDamage;
        
        // 3. 团队保护（细分：自保 / 救人 / 挡刀 + 庇护减伤）
        public decimal DamagePrevented;   // 庇护：通过虚弱 / 减力等手段减少的伤害
        public int NominalBlock;
        public int AllyBlockGiven;
        public decimal SelfBlock;         // 自己给自己挡掉的伤害
        public decimal SupportBlock;      // 给队友提供的格挡（由队友吃伤害时触发）
        public decimal InterceptedDamage; // 替队友转移/拦截到自己身上的伤害
        
        // 4. 资源辅助
        public int NominalEnergyProvided;    // 改名：名义提供
        public int EffectiveEnergyProvided;  // 新增：有效提供（队友真正花掉的）
        public int ClutchEnergyProvided;     // 新增：救急能量（在目标能量为 0 时被消费的那部分）
        public int TotalCardsDrawnForTeam;   // 总策应：帮队友多抽到的牌数
        public int EffectiveCardsDrawnForTeam; // 有效策应：这些牌中被真正打出去的张数

        // 5. 新增：MVP 荣誉墙累计
        public int MvpDamageCount; 
        public int MvpSupportCount;
        public int MvpProtectionCount;
        public int MvpResourceCount;

        // System.Text.Json 默认只序列化属性，这里显式开启字段序列化
        internal static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            IncludeFields = true
        };

        // 评分权重计算器
        // 1. 输出分 (直接伤害1.0, 异常1.0, 辅助增伤1.0)
        public decimal GetDamageScore()
        {
            var w = DPSLedger.Instance.Weights;
            return (DirectDamageDealt * w.Damage_Direct)
                   + ((decimal)EffectivePoisonDamage * w.Damage_Poison)
                   + ((decimal)EffectiveDoomDamage * w.Damage_Doom)
                   + (SupportDamageDealt * w.Damage_Support);
        }

        // 2. 防护分 (庇护 x1.0，自保1.0, 救人1.5, 挡刀2.0)
        public decimal GetProtectionScore(int playerCount)
        {
            var w = DPSLedger.Instance.Weights;
            return (SelfBlock * w.Protect_SelfBlock)
                   + (SupportBlock * w.Protect_SupportBlock)
                   + (InterceptedDamage * w.Protect_Intercept)
                   + (DamagePrevented * w.Protect_Prevented);
        }

        // 3. 辅助分：完全对齐前端能量条的计算方式
        public decimal GetSupportScore()
        {
            decimal efficiency = DPSLedger.Instance.CurrentEfficiency;
            var w = DPSLedger.Instance.Weights;
            decimal energyBase = NominalEnergyProvided + EffectiveEnergyProvided + ClutchEnergyProvided;
            decimal energyScore = energyBase * efficiency;
            // 前端 support_total = support_energy_score + support_draw_score
            // 其中 support_draw_score 目前只使用 TotalCardsDrawnForTeam 作为 1.0x 权重
            return (energyScore * w.Support_Energy) + ((decimal)TotalCardsDrawnForTeam * w.Support_Draw);
        }

        // 合并单局数据到总账
        public void AddCombatStats(PlayerStatsData combatData)
        {
            DirectDamageDealt += combatData.DirectDamageDealt;
            SupportDamageDealt += combatData.SupportDamageDealt;
            NominalPoisonStacks += combatData.NominalPoisonStacks;
            EffectivePoisonDamage += combatData.EffectivePoisonDamage;
            NominalDoomStacks += combatData.NominalDoomStacks;
            EffectiveDoomDamage += combatData.EffectiveDoomDamage;
            DamagePrevented += combatData.DamagePrevented;
            NominalBlock += combatData.NominalBlock;
            AllyBlockGiven += combatData.AllyBlockGiven;
            SelfBlock += combatData.SelfBlock;
            SupportBlock += combatData.SupportBlock;
            InterceptedDamage += combatData.InterceptedDamage;
            NominalEnergyProvided += combatData.NominalEnergyProvided;
            EffectiveEnergyProvided += combatData.EffectiveEnergyProvided;
            ClutchEnergyProvided += combatData.ClutchEnergyProvided;
            TotalCardsDrawnForTeam += combatData.TotalCardsDrawnForTeam;
            EffectiveCardsDrawnForTeam += combatData.EffectiveCardsDrawnForTeam;

            // MVP 状态是在 Settle 时判定的，直接加上判定后的次数
            MvpDamageCount += combatData.MvpDamageCount;
            MvpSupportCount += combatData.MvpSupportCount;
            MvpProtectionCount += combatData.MvpProtectionCount;
            MvpResourceCount += combatData.MvpResourceCount;
        }

        public string ToJson() 
        {
            // 将当前玩家的所有有效数据打包
            return JsonSerializer.Serialize(this, JsonOptions);
        }
    }

        public sealed class DPSLedger
    {
        public static DPSLedger Instance { get; } = new DPSLedger();

        // ===== 权重（乘区）配置：缺字段回退默认 =====
        private DpsWeights _weights = DpsWeights.Defaults();
        private bool _weightsLogged;
        public DpsWeights Weights => _weights;

        private readonly System.Collections.Generic.Dictionary<string, PlayerStatsData> _runStats = new();
        /// <summary>每场战斗结束时记录该玩家的本场 rting，总局 rting = 当前 run 内各场 rting 之和 / 当前 run 内战斗房间数。</summary>
        private readonly Dictionary<string, List<float>> _combatRtingHistory = new();
        /// <summary>已发生的战斗房间数量（小怪/精英/Boss/问号遭遇战均算一间）。</summary>
        private int _combatRoomCount = 0;

        // ===== 总局 rting 持久化（防 SL / 重启清零）=====
        private sealed class PersistedRunRtingData
        {
            /// <summary>用于区分不同 run 的键（来自 RunManager.InitializeShared 的种子参数）。</summary>
            public long RunKey { get; set; }
            public int CombatRoomCount { get; set; }
            public Dictionary<string, List<float>> CombatRtingHistory { get; set; } = new();
        }

        private bool _runRtingLoaded;
        private long _currentRunKey;
        private bool _hasRunKey;

        // --- 核心队列矩阵 ---
        // 易伤/虚弱队列: 怪物ID -> (状态名 -> 施加者列表)
        private readonly System.Collections.Generic.Dictionary<uint, System.Collections.Generic.Dictionary<string, List<DebuffStack>>> _debuffQueues = new(); 
        
        // 毒/灾厄队列: 怪物ID -> (状态名 -> 施加者列表)
        private readonly System.Collections.Generic.Dictionary<uint, System.Collections.Generic.Dictionary<string, List<StatusLayer>>> _statusQueues = new(); 
        
        // 格挡池: 玩家ID -> 护盾千层饼
        private readonly System.Collections.Generic.Dictionary<string, List<BlockLayer>> _shieldPools = new(); 
        
        // 力量专属追踪
        private readonly System.Collections.Generic.Dictionary<string, List<ResourceGift>> _strengthGifts = new(); // 玩家ID -> 谁给我加了力量
        private readonly System.Collections.Generic.Dictionary<uint, List<DebuffStack>> _strDebuffQueues = new();  // 怪物ID -> 谁削了这只怪的力量
        // 易伤类增伤 Power（如 Flanking / Knockdown）施加者：怪物ID -> 施加该增伤的玩家
        private readonly System.Collections.Generic.Dictionary<uint, Player> _flankingAppliers = new();
        private readonly System.Collections.Generic.Dictionary<uint, Player> _knockdownAppliers = new();
        /// <summary>怪物 CombatId -> 摧残(Debilitate)施加者，用于易伤/虚弱边际贡献归属。</summary>
        private readonly System.Collections.Generic.Dictionary<uint, Player> _debilitateAppliers = new();
        // 触媒（Accelerant）：按打出先后顺序记录持有者，用于中毒“额外触发”对半分（一半给触媒持有者辅伤，一半给上毒的人）
        private readonly System.Collections.Generic.List<Player> _accelerantHoldersOrder = new();
        private readonly System.Collections.Generic.Dictionary<Player, int> _accelerantStacks = new();
        private int _poisonTickIndexInPhase; // 本回合内第几次中毒触发，玩家回合开始时重置为 0
        // 全队召唤协同：记录某只宠物的“帮召赞助者 + 赠礼值”（例如 6）
        private sealed class PetSummonInfo
        {
            public Player Sponsor = null!;
            public int Gift;
        }

        private readonly System.Collections.Generic.Dictionary<Creature, PetSummonInfo> _petSummonSponsor = new();
        
        // 本局全队总原始功勋（输出 + 防护）与总能量消耗，用于动态能效锚定
        private decimal _teamTotalRawValue;
        private decimal _teamTotalEnergySpent;
        private decimal _envWeight = 1.0m;
        private CombatState? _currentCombatState;
        // 累积怪物意图总伤害（吃 debuff 后），用于 StandardUnit 分子
        private int _cumulativeIntentDamage;
        private int _lastIntentAccumulatedTurn = -1;

        internal decimal CurrentEfficiency => _teamTotalEnergySpent > 0m ? _teamTotalRawValue / _teamTotalEnergySpent : 0m;

        public void SetEnvironmentWeight(decimal weight)
        {
            _envWeight = Math.Clamp(weight, 0.5m, 2.0m);
        }

        public void SetCurrentTurn(int turnIndex)
        {
            // 仅用于传给前端的时长权重，不参与内部逻辑
            // 通过 NotifyGodotUI 的字典 data["CurrentTurn"] 暴露
            int prev = _currentTurnIndex;
            _currentTurnIndex = Math.Max(0, turnIndex);
            GD.Print($"[DPS-Debug][C#] SetCurrentTurn turnIndex={turnIndex} -> _currentTurnIndex={_currentTurnIndex} (prev={prev})，即将刷新总局 rting");
            // 总局 rting 仅在回合结束时刷新一次
            RefreshRunRtingAtTurnEnd();
        }

        private int _currentTurnIndex;

        // 时长加权：记录每个玩家的“未加权总贡献”和“按时长系数加权后的总贡献”
        private readonly Dictionary<string, decimal> _unweightedRawByPlayer = new();
        private readonly Dictionary<string, decimal> _timeWeightedRawByPlayer = new();

        // 本局战斗数据（用于 MVP 评选与战报，战斗结束时合并到 _runStats）
        private readonly System.Collections.Generic.Dictionary<string, PlayerStatsData> _combatStats = new();
        private bool _inCombat;
        
        // 衍生牌水印、能量补助池
        private readonly System.Collections.Generic.Dictionary<CardModel, Player> _cardWatermarks = new();
        private readonly System.Collections.Generic.Dictionary<string, List<ResourceGift>> _energyAllowancePool = new();
        // 跨玩家抽牌策应：记录“这张牌是由谁帮你抽上来的”，用于判断有效策应
        private readonly System.Collections.Generic.Dictionary<CardModel, Player> _drawSponsors = new();
        private readonly System.Collections.Generic.Dictionary<Creature, uint> _combatIdCache = new();
        // 召唤物归属：Minion Creature -> Master Player
        private readonly System.Collections.Generic.Dictionary<Creature, Player> _minionOwners = new();
        // 怪物护盾伤害池：怪物ID -> (玩家 -> 本层护盾上累计打出的“待结算直伤 / 辅伤”)
        private sealed class BlockDamagePool
        {
            public int Personal; // 护盾碎时将记入 DirectDamageDealt
            public int Support;  // 护盾碎时将记入 SupportDamageDealt
        }

        private readonly System.Collections.Generic.Dictionary<uint, System.Collections.Generic.Dictionary<Player, BlockDamagePool>> _monsterBlockDamage = new();
        // 记录“本回合有一次由伤害导致的护盾破碎”，用于区分自然消散 vs 被攻击打破
        private readonly System.Collections.Generic.HashSet<uint> _blockBrokenByDamage = new();
        // 希望灯塔持有者：用职业 ID 作为 key（例如 IRONCLAD）
        private readonly HashSet<string> _beaconOwners = new();
        // 最近一次触发灯塔的玩家及其自保获得的护盾量
        private Player? _lastBeaconTriggerPlayer;
        private int _lastBeaconTriggerBlock;

        // 储君君王剑铸造账本：每张 SovereignBlade 上，各玩家累计贡献的铸造值
        private sealed class SovereignForgeLedger
        {
            public readonly Dictionary<Player, int> ForgeByPlayer = new();
            public int TotalForge;
        }

        private readonly Dictionary<CardModel, SovereignForgeLedger> _sovereignForge = new();

        // 记录某次对君王之剑的铸造：sponsor 为本次真正提供铸造的人（可与剑的拥有者不同）
        public void RecordSovereignForge(CardModel sword, Player sponsor, int amount)
        {
            try
            {
                if (sword == null || sponsor == null || amount <= 0)
                    return;

                if (!_sovereignForge.TryGetValue(sword, out var ledger))
                {
                    ledger = new SovereignForgeLedger();
                    _sovereignForge[sword] = ledger;
                }

                if (!ledger.ForgeByPlayer.TryGetValue(sponsor, out var old))
                    old = 0;

                int next = old + amount;
                ledger.ForgeByPlayer[sponsor] = next;
                ledger.TotalForge += amount;

                GD.Print($"[DPS][Forge] sponsor={sponsor.Character.Id.Entry} sword={sword.Id.Entry} +{amount} total={ledger.TotalForge}");
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[DPS][Forge] RecordSovereignForge failed: {ex}");
            }
        }

        // 注册 / 注销 Flanking / Knockdown 等乘区增伤施加者
        public void RegisterMultiplierBuff(Creature monster, string kind, Player applier)
        {
            if (monster == null || applier == null) return;
            uint id = GetCombatIdSafe(monster);
            if (id == 0) return;

            if (kind == "flanking")
                _flankingAppliers[id] = applier;
            else if (kind == "knockdown")
                _knockdownAppliers[id] = applier;
        }

        public void UnregisterMultiplierBuff(Creature monster, string kind, Player applier)
        {
            if (monster == null) return;
            uint id = GetCombatIdSafe(monster);
            if (id == 0) return;

            if (kind == "flanking")
                _flankingAppliers.Remove(id);
            else if (kind == "knockdown")
                _knockdownAppliers.Remove(id);
        }

        /// <summary>触媒（Accelerant）：玩家获得触媒时按顺序登记，用于中毒额外触发的对半分。amount 为获得的层数（正数）。</summary>
        public void RegisterAccelerantHolder(Player holder, int amount = 1)
        {
            if (holder == null || amount <= 0) return;
            if (!_accelerantStacks.TryGetValue(holder, out int stacks)) stacks = 0;
            int wasZero = stacks;
            stacks += amount;
            _accelerantStacks[holder] = stacks;
            if (wasZero == 0 && stacks > 0 && !_accelerantHoldersOrder.Contains(holder))
            {
                _accelerantHoldersOrder.Add(holder);
                GD.Print($"[DPS][Accelerant] Register holder (order {_accelerantHoldersOrder.Count}): {holder.Character.Id.Entry}");
            }
        }

        /// <summary>触媒：玩家失去触媒时从顺序列表移除。amount 为失去的层数（正数）。</summary>
        public void UnregisterAccelerantHolder(Player holder, int amount = 1)
        {
            if (holder == null || amount <= 0) return;
            if (!_accelerantStacks.TryGetValue(holder, out int stacks)) return;
            stacks = Math.Max(0, stacks - amount);
            if (stacks == 0)
            {
                _accelerantStacks.Remove(holder);
                _accelerantHoldersOrder.Remove(holder);
                GD.Print($"[DPS][Accelerant] Unregister holder: {holder.Character.Id.Entry}");
            }
            else
                _accelerantStacks[holder] = stacks;
        }

        /// <summary>每回合开始时重置“本回合中毒触发序号”，以便第 1 次=正常给上毒，第 2 次起=额外触发对半分。</summary>
        public void ResetPoisonTickPhase()
        {
            _poisonTickIndexInPhase = 0;
        }

        // 取一名“乘区增伤施加者”，优先 Knockdown，其次 Flanking
        private Player? GetMultiplierApplier(uint monsterId)
        {
            if (_knockdownAppliers.TryGetValue(monsterId, out var kd) && kd != null)
                return kd;
            if (_flankingAppliers.TryGetValue(monsterId, out var fl) && fl != null)
                return fl;
            return null;
        }

        /// <summary>摧残施加者：战斗内登记/清除；护盾结算与 ProcessMonsterAttack 会读取。</summary>
        public void RegisterDebilitateApplier(Creature monster, Player applier)
        {
            if (monster == null || applier == null) return;
            uint id = GetCombatIdSafe(monster);
            if (id == 0) return;
            _debilitateAppliers[id] = applier;
        }

        public void UnregisterDebilitateApplier(Creature monster)
        {
            if (monster == null) return;
            uint id = GetCombatIdSafe(monster);
            if (id == 0) return;
            _debilitateAppliers.Remove(id);
        }

        private static bool HasPaperPhrog(Player? p)
        {
            if (p?.Relics == null) return false;
            foreach (var r in p.Relics)
            {
                if (r != null && r.GetType().Name == "PaperPhrog") return true;
            }
            return false;
        }

        private static bool HasPaperKrane(Player? p)
        {
            if (p?.Relics == null) return false;
            foreach (var r in p.Relics)
            {
                if (r != null && r.GetType().Name == "PaperKrane") return true;
            }
            return false;
        }

        /// <summary>当前易伤总倍率：无易伤 1；基础 1.5；纸蛙 1.75；摧残 2.0 或 2.5（有纸蛙时）。</summary>
        private static decimal GetVulnerableMultiplier(Creature monster, Creature attacker)
        {
            if (monster == null || !monster.HasPower<VulnerablePower>()) return 1m;
            bool hasPaperPhrog = HasPaperPhrog(attacker?.Player);
            bool hasDebilitate = monster.GetPower<DebilitatePower>() != null;
            if (hasDebilitate) return hasPaperPhrog ? 2.5m : 2.0m;
            return hasPaperPhrog ? 1.75m : 1.5m;
        }

        /// <summary>当前虚弱乘数（敌人造成的伤害倍数）：无虚弱 1；基础 0.75；纸鹤 0.6；摧残 0.5 或 0.2（有纸鹤时）。</summary>
        private static decimal GetWeakMultiplier(Creature monster, Creature victim)
        {
            if (monster == null || !monster.HasPower<WeakPower>()) return 1m;
            bool hasPaperKrane = HasPaperKrane(victim?.Player);
            bool hasDebilitate = monster.GetPower<DebilitatePower>() != null;
            if (hasDebilitate) return hasPaperKrane ? 0.2m : 0.5m;
            return hasPaperKrane ? 0.6m : 0.75m;
        }

        private void AccumulateBlockedPersonal(uint monsterId, Player attacker, int personalAmount)
        {
            if (personalAmount <= 0 || attacker == null) return;
            if (!_monsterBlockDamage.TryGetValue(monsterId, out var map))
            {
                map = new System.Collections.Generic.Dictionary<Player, BlockDamagePool>();
                _monsterBlockDamage[monsterId] = map;
            }

            if (!map.TryGetValue(attacker, out var pool))
            {
                pool = new BlockDamagePool();
                map[attacker] = pool;
            }
            pool.Personal += personalAmount;
        }

        private void AccumulateBlockedSupport(uint monsterId, Player provider, int supportAmount)
        {
            if (supportAmount <= 0 || provider == null) return;
            if (!_monsterBlockDamage.TryGetValue(monsterId, out var map))
            {
                map = new System.Collections.Generic.Dictionary<Player, BlockDamagePool>();
                _monsterBlockDamage[monsterId] = map;
            }

            if (!map.TryGetValue(provider, out var pool))
            {
                pool = new BlockDamagePool();
                map[provider] = pool;
            }
            pool.Support += supportAmount;
        }

        // 全队召唤：登记某只宠物的帮召赞助者及赠礼值（例如 LegionOfBone/Afterlife 等带来的 “summon gift 6”）
        public void RegisterPetSummonGift(Creature pet, Player sponsor, int gift)
        {
            try
            {
                if (pet == null || sponsor == null || gift <= 0)
                    return;

                _petSummonSponsor[pet] = new PetSummonInfo
                {
                    Sponsor = sponsor,
                    Gift = gift
                };

                GD.Print($"[DPS][PetGift][Register] pet={pet.Name} sponsor={sponsor.Character.Id.Entry} gift={gift}");
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[DPS][PetGift][Register] failed: {ex}");
            }
        }

        public bool TryGetPetSummonGift(Creature pet, out Player? sponsor, out int gift)
        {
            sponsor = null;
            gift = 0;
            try
            {
                if (pet == null) return false;
                if (_petSummonSponsor.TryGetValue(pet, out var info) && info != null && info.Sponsor != null && info.Gift > 0)
                {
                    sponsor = info.Sponsor;
                    gift = info.Gift;
                    return true;
                }
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[DPS][PetGift][TryGet] failed: {ex}");
            }
            return false;
        }

        public bool TryConsumePetSummonGift(Creature pet, out Player? sponsor, out int gift)
        {
            sponsor = null;
            gift = 0;
            try
            {
                if (pet == null) return false;
                if (_petSummonSponsor.TryGetValue(pet, out var info) && info != null && info.Sponsor != null && info.Gift > 0)
                {
                    sponsor = info.Sponsor;
                    gift = info.Gift;
                    _petSummonSponsor.Remove(pet);
                    GD.Print($"[DPS][PetGift][Consume] pet={pet.Name} sponsor={sponsor.Character.Id.Entry} gift={gift}");
                    return true;
                }
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[DPS][PetGift][Consume] failed: {ex}");
            }
            return false;
        }

        // 赠牌辅助记分：按 效果 / (费用+1) 折算
        private static int GetGiftDenominator(CardModel card)
        {
            try
            {
                int cost = (int)card.EnergyCost.GetWithModifiers(MegaCrit.Sts2.Core.Entities.Cards.CostModifiers.All);
                if (cost < 0) cost = 0;
                return cost + 1;
            }
            catch
            {
                return 1;
            }
        }

        public void RegisterGiftDamage(CardModel card, Player owner, int damage)
        {
            try
            {
                if (card == null || owner == null || damage <= 0) return;
                if (!_cardWatermarks.TryGetValue(card, out var sponsor)) return;
                if (sponsor == null || sponsor == owner) return;

                int denom = GetGiftDenominator(card);
                int score = Math.Max(1, damage / denom);
                int scoreToSource = score / 2;
                int scoreToOwner = score - scoreToSource;

                var sponsorStats = GetOrCreateStats(sponsor);
                sponsorStats.SupportDamageDealt += scoreToSource;
                NotifyGodotUI(sponsorStats.PlayerName);

                var ownerStats = GetOrCreateStats(owner);
                ownerStats.DirectDamageDealt += scoreToOwner;
                NotifyGodotUI(ownerStats.PlayerName);

                GD.Print($"[DPS][Gift][Damage] sponsor={sponsor.Character.Id.Entry} owner={owner.Character.Id.Entry} card={card.Id.Entry} score={score} -> 来源辅伤={scoreToSource} 打出者直伤={scoreToOwner}");
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[DPS][Gift][Damage] failed: {ex}");
            }
        }

        public void RegisterGiftBlock(CardModel card, Player receiver, int blockAmount)
        {
            try
            {
                if (card == null || receiver == null || blockAmount <= 0) return;
                if (!_cardWatermarks.TryGetValue(card, out var sponsor)) return;
                if (sponsor == null || sponsor == receiver) return;

                int denom = GetGiftDenominator(card);
                int score = Math.Max(1, blockAmount / denom);

                var stats = GetOrCreateStats(sponsor);
                stats.SupportBlock += score;

                GD.Print($"[DPS][Gift][Block] sponsor={sponsor.Character.Id.Entry} receiver={receiver.Character.Id.Entry} card={card.Id.Entry} block={blockAmount} score={score}");
                NotifyGodotUI(stats.PlayerName);
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[DPS][Gift][Block] failed: {ex}");
            }
        }

        public void RegisterGiftDraw(CardModel card, Player receiver, int extraCards)
        {
            try
            {
                if (card == null || receiver == null || extraCards <= 0) return;
                if (!_cardWatermarks.TryGetValue(card, out var sponsor)) return;
                if (sponsor == null || sponsor == receiver) return;

                int denom = GetGiftDenominator(card);
                int score = Math.Max(1, extraCards / denom);

                var stats = GetOrCreateStats(sponsor);
                stats.TotalCardsDrawnForTeam += score;

                GD.Print($"[DPS][Gift][Draw] sponsor={sponsor.Character.Id.Entry} receiver={receiver.Character.Id.Entry} card={card.Id.Entry} extra={extraCards} score={score}");
                NotifyGodotUI(stats.PlayerName);
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[DPS][Gift][Draw] failed: {ex}");
            }
        }

        // 记录一次“跨玩家抽牌”的策应来源，用于后续判断这张牌是否被真正打出去
        public void RegisterDrawSponsor(CardModel card, Player sponsor, Player receiver)
        {
            try
            {
                if (card == null || sponsor == null || receiver == null) return;
                if (sponsor == receiver) return;

                _drawSponsors[card] = sponsor;
                GD.Print($"[DPS][DrawGift][Track] sponsor={sponsor.Character.Id.Entry} receiver={receiver.Character.Id.Entry} card={card.Id.Entry}");
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[DPS][DrawGift][Track] failed: {ex}");
            }
        }

        // 若某张牌是“我帮你抽上的”，在它被打出时消费这条水印并记一次有效策应
        public void TryConsumeDrawSponsor(CardModel? card)
        {
            try
            {
                if (card == null) return;
                if (!_drawSponsors.TryGetValue(card, out var sponsor) || sponsor == null)
                    return;

                _drawSponsors.Remove(card);

                var stats = GetOrCreateStats(sponsor);
                stats.EffectiveCardsDrawnForTeam++;
                GD.Print($"[DPS][DrawGift][Use] sponsor={sponsor.Character.Id.Entry} card={card.Id.Entry} effectiveTotal={stats.EffectiveCardsDrawnForTeam}");
                NotifyGodotUI(stats.PlayerName);
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[DPS][DrawGift][Use] failed: {ex}");
            }
        }

        public void MarkBlockBrokenByDamage(Creature monster)
        {
            if (monster == null) return;
            uint id = GetCombatIdSafe(monster);
            if (id == 0) return;
            _blockBrokenByDamage.Add(id);
        }

        public void HandleBlockBroken(Creature monster)
        {
            if (monster == null) return;
            uint id = GetCombatIdSafe(monster);
            if (id == 0) return;

            // 若是由伤害导致的护盾破碎，则结算护盾池；否则直接清空（视作白打）
            if (_blockBrokenByDamage.Remove(id))
            {
                FlushMonsterBlockDamageOnBreak(monster);
            }
            else
            {
                _monsterBlockDamage.Remove(id);
            }
        }

        // 君王之剑伤害拆分：根据 _sovereignForge 中的占比，将本次直伤在自铸者与他人铸造者之间分摊
        // attacker: 本次攻击者玩家；sourceCreature: 实际攻击 Creature（用于还原 CardModel）
        public void SplitSovereignDamage(Player attacker, Creature sourceCreature, int damagePortion)
        {
            try
            {
                if (attacker == null || sourceCreature == null || damagePortion <= 0)
                    return;

                // 仅在攻击来源确实是君王之剑时才进行拆分
                CardModel? card = null;
                // 简化：假定本次攻击的来源卡已经在 _sovereignForge 中登记过，
                // 直接遍历找到 attacker 作为拥有者的那一张 SovereignBlade。
                foreach (var kv in _sovereignForge.Keys)
                {
                    if (kv != null && kv.Owner == attacker)
                    {
                        card = kv;
                        break;
                    }
                }

                if (card == null || !_sovereignForge.TryGetValue(card, out var ledger))
                    return;
                if (ledger.TotalForge <= 0)
                    return;

                int remaining = damagePortion;

                var attackerStats = GetOrCreateStats(attacker);
                foreach (var kv in ledger.ForgeByPlayer)
                {
                    var p = kv.Key;
                    int forge = kv.Value;
                    if (p == null || forge <= 0)
                        continue;

                    int share = (int)Math.Round(damagePortion * (forge / (decimal)ledger.TotalForge));
                    if (share <= 0)
                        continue;

                    remaining -= share;

                    var stats = GetOrCreateStats(p);
                    if (p == attacker)
                        stats.DirectDamageDealt += share;
                    else
                    {
                        int toSource = share / 2;
                        int toAttacker = share - toSource;
                        stats.SupportDamageDealt += toSource;
                        attackerStats.DirectDamageDealt += toAttacker;
                    }
                }

                if (remaining != 0)
                    GetOrCreateStats(attacker).DirectDamageDealt += remaining;
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[DPS][Forge] SplitSovereignDamage failed: {ex}");
            }
        }
        
        // 本局战斗用于 UI 的三条能量条阈值（伤害 / 防守 / 支援）
        private float _offenseThreshold = 100f;
        private float _defenseThreshold = 75f;
        private float _supportThreshold = 20f;
        // 当前战斗的玩家人数（用于庇护减伤的动态权重）
        private int _playerCountForCurrentCombat = 1;

        private DPSLedger()
        {
            // 尽早准备默认 cfg（若无权限写入也没关系），真正加载在 OnCombatStart / NotifyGodotUI 里会兜底
            TryLoadWeightsOnce();
            // RunKey 需在 RunManager.InitializeShared 之后才能确定，
            // 因此总局 rting 的持久化加载会在 SetCurrentRunKey 中触发。
        }

        private string GetPersistentRunRtingPath()
        {
            try
            {
                // user:// 会落在当前存档/平台对应的用户目录下（同一个档保持一致）
                string basePath = ProjectSettings.GlobalizePath("user://");
                return Path.Combine(basePath, "RunRting", "run_rting.json");
            }
            catch
            {
                return "user://RunRting/run_rting.json";
            }
        }

        private void TryLoadPersistentRunRting()
        {
            if (_runRtingLoaded) return;
            _runRtingLoaded = true;
            if (!_hasRunKey)
            {
                GD.Print("[DPS-Rting][Persist] 当前 RunKey 未初始化，暂不加载总局账本。");
                return;
            }
            try
            {
                string path = GetPersistentRunRtingPath();
                if (!File.Exists(path))
                {
                    GD.Print($"[DPS-Rting][Persist] 未找到持久化文件，使用空白总局账本。path={path}");
                    return;
                }

                string json = File.ReadAllText(path);
                var data = JsonSerializer.Deserialize<PersistedRunRtingData>(json);
                if (data == null)
                {
                    GD.PrintErr($"[DPS-Rting][Persist] 读取失败（json 反序列化为 null），使用空白总局账本。path={path}");
                    return;
                }

                if (data.RunKey != _currentRunKey)
                {
                    GD.Print($"[DPS-Rting][Persist] 检测到不同 RunKey（旧={data.RunKey}, 新={_currentRunKey}），清空旧总局账本。path={path}");
                    _combatRoomCount = 0;
                    _combatRtingHistory.Clear();
                    return;
                }

                _combatRoomCount = Math.Max(0, data.CombatRoomCount);
                _combatRtingHistory.Clear();
                foreach (var kv in data.CombatRtingHistory)
                {
                    if (string.IsNullOrEmpty(kv.Key) || kv.Value == null) continue;
                    _combatRtingHistory[kv.Key] = kv.Value.Where(v => !float.IsNaN(v) && !float.IsInfinity(v)).ToList();
                }

                GD.Print($"[DPS-Rting][Persist] 已加载总局账本：combatRooms={_combatRoomCount} players={_combatRtingHistory.Count} path={path}");
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[DPS-Rting][Persist] 加载失败，使用空白总局账本。ex={ex}");
            }
        }

        private void TrySavePersistentRunRting()
        {
            if (!_hasRunKey)
            {
                GD.Print("[DPS-Rting][Persist] 当前 RunKey 未初始化，跳过保存总局账本。");
                return;
            }
            try
            {
                string path = GetPersistentRunRtingPath();
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                var data = new PersistedRunRtingData
                {
                    RunKey = _currentRunKey,
                    CombatRoomCount = _combatRoomCount,
                    CombatRtingHistory = _combatRtingHistory
                };
                string json = JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(path, json);
                GD.Print($"[DPS-Rting][Persist] 已保存总局账本：combatRooms={_combatRoomCount} players={_combatRtingHistory.Count} path={path}");
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[DPS-Rting][Persist] 保存失败（可忽略）。ex={ex}");
            }
        }

        /// <summary>由 HookPatches 在 RunManager.InitializeShared Postfix 中调用，设置当前 run 的区分键。</summary>
        public void SetCurrentRunKey(long runKey)
        {
            if (runKey == 0)
                return;

            if (_hasRunKey && _currentRunKey == runKey)
                return;

            _currentRunKey = runKey;
            _hasRunKey = true;
            _runRtingLoaded = false;
            TryLoadPersistentRunRting();
        }

        private string GetWeightsCfgPath()
        {
            try
            {
                // 以本 DLL 所在目录为根：...\mods\SlayDPSMod\
                string asm = System.Reflection.Assembly.GetExecutingAssembly().Location;
                string? dir = System.IO.Path.GetDirectoryName(asm);
                if (string.IsNullOrEmpty(dir))
                    return "dps_weights.cfg";
                return System.IO.Path.Combine(dir, "dps_weights.cfg");
            }
            catch
            {
                return "dps_weights.cfg";
            }
        }

        private void TryLoadWeightsOnce()
        {
            try
            {
                string cfgPath = GetWeightsCfgPath();
                DpsWeights.EnsureCfgExists(cfgPath);
                _weights = DpsWeights.LoadOrDefault(cfgPath);

                if (!_weightsLogged)
                {
                    string src = string.IsNullOrEmpty(_weights.LoadedFromPath) ? "(default)" : _weights.LoadedFromPath;
                    GD.Print($"[DPS][Weights] 已加载权重 cfg: {src}");
                    GD.Print($"[DPS][Weights] 生效权重: {_weights.ToLogString()}");
                    _weightsLogged = true;
                }
            }
            catch (Exception ex)
            {
                if (!_weightsLogged)
                {
                    GD.PrintErr($"[DPS][Weights] 加载权重失败，使用默认。ex={ex}");
                    GD.Print($"[DPS][Weights] 生效权重: {_weights.ToLogString()}");
                    _weightsLogged = true;
                }
            }
        }

        public void RegisterBeaconOwner(Player p)
        {
            if (p?.Character?.Id == null) return;
            _beaconOwners.Add(p.Character.Id.Entry);
        }

        public void UnregisterBeaconOwner(Player p)
        {
            if (p?.Character?.Id == null) return;
            _beaconOwners.Remove(p.Character.Id.Entry);
        }

        /// <summary>安全获取 Creature 的 CombatId，怪物死亡后从缓存取，避免致命一击丢失易伤/灾厄归属。</summary>
        public uint GetCombatIdSafe(Creature c)
        {
            if (c == null) return 0;
            if (c.CombatId.HasValue)
            {
                _combatIdCache[c] = c.CombatId.Value;
                return c.CombatId.Value;
            }
            return _combatIdCache.TryGetValue(c, out var cached) ? cached : 0;
        }

        /// <summary>为召唤物登记主人。</summary>
        public void RegisterMinionOwner(Creature minion, Player owner)
        {
            if (minion == null || owner == null) return;
            _minionOwners[minion] = owner;
        }

        /// <summary>若来源是召唤物 / 宠物，则返回其主人；否则返回原本的玩家。</summary>
        public Player? ResolveTrueOwnerFromCreature(Creature source)
        {
            if (source == null) return null;
            if (source.IsPlayer) return source.Player;

            // 1) 先检查是否为宠物 / 奥斯提等：挂在某个玩家身上的 Pet
            if (source.PetOwner != null)
                return source.PetOwner;

            // 2) 再检查是否为标记过的召唤物
            if (_minionOwners.TryGetValue(source, out var master) && master != null)
                return master;

            // 3) 兜底：Creature 自身是否挂在某个 Player 上
            return source.Player;
        }

        public PlayerStatsData GetOrCreateStats(Player p)
        {
            // 职业 ID 仍然作为稳定的职业标识
            string classId = p.Character.Id.Entry;

            // 优先尝试从平台层拿到“玩家昵称 / Steam 名字”
            string displayName = classId;
            try
            {
                var runMgr = MegaCrit.Sts2.Core.Runs.RunManager.Instance;
                if (runMgr != null && runMgr.NetService != null)
                {
                    // 单人或伪联机模式下，本地玩家 NetId 通常是 1，需要映射到真实 SteamId
                    ulong platformId = p.NetId;
                    if (platformId == 1UL && runMgr.IsSinglePlayerOrFakeMultiplayer)
                    {
                        platformId = MegaCrit.Sts2.Core.Platform.PlatformUtil.GetLocalPlayerId(runMgr.NetService.Platform);
                    }

                    string platformName = MegaCrit.Sts2.Core.Platform.PlatformUtil.GetPlayerName(
                        runMgr.NetService.Platform,
                        platformId
                    );

                    if (!string.IsNullOrEmpty(platformName))
                    {
                        displayName = platformName;
                    }
                }
            }
            catch
            {
                // 平台层异常时静默回退到职业 ID
            }

            // 以显示名作为统计主键；若平台名缺失，则退回职业 ID
            string key = displayName;

            if (!_runStats.TryGetValue(key, out _))
                _runStats[key] = new PlayerStatsData
                {
                    PlayerName = key,
                    DisplayName = displayName,
                    ClassId = classId
                };

            if (_inCombat)
            {
                if (!_combatStats.TryGetValue(key, out var combatStats))
                    _combatStats[key] = new PlayerStatsData
                    {
                        PlayerName = key,
                        DisplayName = displayName,
                        ClassId = classId
                    };
                return _combatStats[key];
            }
            return _runStats[key];
        }

        // ==========================================
        // 模块 1：输出与辅助 (含力量剥离与比例拆分)
        // ==========================================
        /// <summary>
        /// 记录一次“玩家视角”的对怪物伤害。
        /// respectSupportSplits=false 时，仅将真实掉血直接计入直伤，不做易伤/力量等辅助拆分
        /// （例如机器人球、某些 Unpowered 源的伤害，不希望吃到易伤辅伤）。
        /// </summary>
        public void ProcessPlayerAttack(Creature monster, Creature attacker, int dmgWithAllStr, int hitCount, int actualUnblockedDamage, bool respectSupportSplits)
        {
            if (monster == null || attacker?.Player == null) return;
            uint mId = GetCombatIdSafe(monster);

            // 【核心修复】：时光倒流，还原受击前真实血量
            int targetHpBeforeHit = monster.CurrentHp + actualUnblockedDamage;

            // 1. 力量剥离：算出有多少力量是队友给的
            int giftedStr = 0;
            string attackerId = attacker.Player.Character.Id.Entry;
            if (_strengthGifts.TryGetValue(attackerId, out var gifts)) giftedStr = gifts.Sum(g => g.Amount);
            
            // 基础伤害 (扣除队友给的力量)
            int ownBaseDmg = Math.Max(0, dmgWithAllStr - giftedStr);

            bool isVuln = monster.HasPower<VulnerablePower>();
            bool isWeak = attacker.HasPower<WeakPower>();
            bool isIntangible = monster.HasPower<IntangiblePower>();
            decimal vMult = 1.5m;
            decimal wMult = 0.75m;

            // 2. 模拟无辅助
            int step1_NoSupp = ownBaseDmg;
            int step2_NoSupp = isWeak ? (int)Math.Floor(step1_NoSupp * wMult) : step1_NoSupp;
            int final_NoSupp = isIntangible ? 1 : step2_NoSupp;

            // 3. 模拟实际带Buff情况
            int step1_Actual = dmgWithAllStr;
            int step2_Actual = isVuln ? (int)Math.Floor(step1_Actual * vMult) : step1_Actual;
            int final_Actual = isWeak ? (int)Math.Floor(step2_Actual * wMult) : step2_Actual;
            if (isIntangible) final_Actual = 1;

            // 若不需要做各种辅助拆分（如机器人球等 Unpowered 源），直接按真实掉血计入直伤后返回
            if (!respectSupportSplits)
            {
                int effectiveTotalSimple = Math.Max(0, actualUnblockedDamage * hitCount);
                GetOrCreateStats(attacker.Player).DirectDamageDealt += effectiveTotalSimple;
                // 若是君王之剑，按铸造占比分摊这部分直伤 / 辅伤
                SplitSovereignDamage(attacker.Player, attacker, effectiveTotalSimple);
                return;
            }

            // 4. 【边际贡献】防溢出 + 易伤/纸蛙/摧残按公式拆分
            int rawTotal = actualUnblockedDamage * hitCount;
            int effectiveTotal = Math.Min(rawTotal, targetHpBeforeHit);
            if (rawTotal > targetHpBeforeHit)
            {
                GD.Print($"[DPS][OverkillDebug] target={monster.Name} rawTotal={rawTotal} "
                    + $"hpBeforeHit={targetHpBeforeHit} effectiveTotal={effectiveTotal}");
            }
            decimal currentVulnMult = GetVulnerableMultiplier(monster, attacker);
            decimal baseDmgDecimal = currentVulnMult > 0 ? (decimal)effectiveTotal / currentVulnMult : (decimal)effectiveTotal;
            decimal totalVulnContribution = (decimal)effectiveTotal - baseDmgDecimal;

            // 力量辅助：额外伤害一半给来源（辅伤），一半给造成伤害的玩家（直伤）
            int strBonus = giftedStr * hitCount;
            int creditedSupport = 0;
            if (strBonus > 0 && gifts != null && gifts.Count > 0)
            {
                var strProvider = gifts[0].Provider;
                var strStats = GetOrCreateStats(strProvider);
                int strToSource = strBonus / 2;
                int strToAttacker = strBonus - strToSource;
                strStats.SupportDamageDealt += strToSource;
                creditedSupport += strBonus;
                NotifyGodotUI(strStats.PlayerName);
                // 另一半记给攻击者直伤，在下方 effectivePersonal 累加
                baseDmgDecimal += strToAttacker;
            }

            // 易伤边际：贡献值 = 实际数值 - (实际数值/当前总倍率)*原始倍率；按来源拆分；额外伤害一半给来源一半给攻击者
            int effectivePersonal = (int)Math.Floor(baseDmgDecimal);
            int vulnCredited = 0;
            if (totalVulnContribution > 0 && currentVulnMult > 1m)
            {
                decimal denom = currentVulnMult - 1m;
                decimal vulnShare = 0.5m / denom;  // 基础易伤 1.0->1.5
                decimal paperFrogShare = (HasPaperPhrog(attacker.Player) ? 0.25m : 0m) / denom;
                decimal debilitateMultBefore = HasPaperPhrog(attacker.Player) ? 1.75m : 1.5m;
                decimal debilitateShare = (currentVulnMult - debilitateMultBefore) / denom;

                int vulnPart = (int)Math.Round(totalVulnContribution * vulnShare);
                int paperFrogPart = (int)Math.Round(totalVulnContribution * paperFrogShare);
                int debilitatePart = (int)Math.Round(totalVulnContribution * debilitateShare);
                int remainder = (int)totalVulnContribution - vulnPart - paperFrogPart - debilitatePart;

                // 纸蛙为攻击者自身增益 → 计入直伤（排除规则）
                effectivePersonal += paperFrogPart + remainder;

                if (vulnPart > 0 && _debuffQueues.TryGetValue(mId, out var pq) &&
                    pq.TryGetValue("vulnerable", out var vq) && vq.Count > 0)
                {
                    var vulnApplier = vq[0].Applier;
                    if (vulnApplier != attacker.Player)
                    {
                        var suppStats = GetOrCreateStats(vulnApplier);
                        int vulnToSource = vulnPart / 2;
                        int vulnToAttacker = vulnPart - vulnToSource;
                        suppStats.SupportDamageDealt += vulnToSource;
                        effectivePersonal += vulnToAttacker;
                        creditedSupport += vulnPart;
                        NotifyGodotUI(suppStats.PlayerName);
                    }
                    else
                        effectivePersonal += vulnPart;
                }
                else if (vulnPart > 0)
                    effectivePersonal += vulnPart;

                if (debilitatePart > 0 && _debilitateAppliers.TryGetValue(mId, out var debApplier) && debApplier != null && debApplier != attacker.Player)
                {
                    var debStats = GetOrCreateStats(debApplier);
                    int debToSource = debilitatePart / 2;
                    int debToAttacker = debilitatePart - debToSource;
                    debStats.SupportDamageDealt += debToSource;
                    effectivePersonal += debToAttacker;
                    creditedSupport += debilitatePart;
                    NotifyGodotUI(debStats.PlayerName);
                }
                else if (debilitatePart > 0)
                    effectivePersonal += debilitatePart;

                vulnCredited = vulnPart + paperFrogPart + debilitatePart + remainder;
            }

            // 其余未分配增伤：Flanking / Knockdown 等乘区（沿用原比例得到的 supportBonusTotal 扣掉已分配）
            float personalRatio = final_Actual > 0 ? (float)final_NoSupp / final_Actual : 1f;
            int supportBonusTotal = effectiveTotal - (int)Math.Floor(effectiveTotal * personalRatio);
            int remainingSupport = Math.Max(0, supportBonusTotal - creditedSupport - vulnCredited);
            if (remainingSupport > 0)
            {
                var multApplier = GetMultiplierApplier(mId);
                if (multApplier != null && multApplier != attacker.Player)
                {
                    var multStats = GetOrCreateStats(multApplier);
                    int multToSource = remainingSupport / 2;
                    int multToAttacker = remainingSupport - multToSource;
                    multStats.SupportDamageDealt += multToSource;
                    effectivePersonal += multToAttacker;
                    NotifyGodotUI(multStats.PlayerName);
                }
                else
                    effectivePersonal += remainingSupport;
            }

            // 结算最终个人有效直伤（含“额外伤害一半给造成伤害的玩家”）
            GetOrCreateStats(attacker.Player).DirectDamageDealt += effectivePersonal;
            // 若是君王之剑，按铸造占比分摊这部分直伤 / 辅伤
            SplitSovereignDamage(attacker.Player, attacker, effectivePersonal);
            
            // 【保留 Debug 探针】
            GD.Print($"[DPS-Attack] {attacker.Player.Character.Id.Entry} 攻击 {monster.Name} | 真实造成伤害: {actualUnblockedDamage}x{hitCount} | 剥离力量: {giftedStr} | 最终直伤 (+{effectivePersonal}) | 乘区剩余辅伤估算 (+{supportBonusTotal})");
        }

        /// <summary>
        /// 针对“打在护盾上的伤害”做一次同样的乘区拆分，但不立即记分：
        /// - 力量 / 易伤 / Flanking / Knockdown 等带来的辅伤累积到护盾池 Support；
        /// - 归属攻击者本人的那部分“有效直伤”累积到护盾池 Personal；
        /// 等护盾真正破裂时一次性结算。如果护盾未碎而自然消散，则这部分完全不计入分数。
        /// </summary>
        public void ProcessBlockedHit(Creature monster, Creature attacker, int dmgWithAllStr, int hitCount, int blockedAmount, bool respectSupportSplits)
        {
            if (monster == null || attacker?.Player == null) return;
            uint mId = GetCombatIdSafe(monster);
            if (mId == 0) return;

            int giftedStr = 0;
            string attackerId = attacker.Player.Character.Id.Entry;
            if (_strengthGifts.TryGetValue(attackerId, out var gifts)) giftedStr = gifts.Sum(g => g.Amount);

            int ownBaseDmg = Math.Max(0, dmgWithAllStr - giftedStr);

            bool isVuln = monster.HasPower<VulnerablePower>();
            bool isWeak = attacker.HasPower<WeakPower>();
            bool isIntangible = monster.HasPower<IntangiblePower>();
            decimal vMult = 1.5m;
            decimal wMult = 0.75m;

            // 不做溢出限制：对护盾而言，blockedAmount 就是“真正有效”的总量
            int step1_NoSupp = ownBaseDmg;
            int step2_NoSupp = isWeak ? (int)Math.Floor(step1_NoSupp * wMult) : step1_NoSupp;
            int final_NoSupp = isIntangible ? 1 : step2_NoSupp;

            int step1_Actual = dmgWithAllStr;
            int step2_Actual = isVuln ? (int)Math.Floor(step1_Actual * vMult) : step1_Actual;
            int final_Actual = isWeak ? (int)Math.Floor(step2_Actual * wMult) : step2_Actual;
            if (isIntangible) final_Actual = 1;

            if (!respectSupportSplits)
            {
                int total = Math.Max(0, blockedAmount * hitCount);
                AccumulateBlockedPersonal(mId, attacker.Player, total);
                return;
            }

            int effectiveTotal = Math.Max(0, blockedAmount * hitCount);
            decimal currentVulnMult = GetVulnerableMultiplier(monster, attacker);
            decimal baseDmgDecimal = currentVulnMult > 0 ? (decimal)effectiveTotal / currentVulnMult : (decimal)effectiveTotal;
            decimal totalVulnContribution = (decimal)effectiveTotal - baseDmgDecimal;

            // 快速路径：怪物无易伤/摧残、攻击者无队友力量、无 Flanking/Knockdown 时，打盾伤害 100% 记给攻击者，避免 personalRatio/舍入导致“纯个人”打盾被折扣
            bool hasVulnFromOthers = totalVulnContribution > 0 && currentVulnMult > 1m &&
                _debuffQueues.TryGetValue(mId, out var vqTest) && vqTest.TryGetValue("vulnerable", out var vqList) && vqList.Count > 0 && vqList[0].Applier != attacker.Player;
            int strBonus = giftedStr * hitCount;
            bool hasStrGift = strBonus > 0 && gifts != null && gifts.Count > 0;
            bool hasMultApplier = GetMultiplierApplier(mId) != null;
            if (!hasVulnFromOthers && !hasStrGift && !hasMultApplier)
            {
                AccumulateBlockedPersonal(mId, attacker.Player, effectiveTotal);
                return;
            }

            int creditedSupport = 0;
            int effectivePersonal = (int)Math.Floor(baseDmgDecimal);
            if (strBonus > 0 && gifts != null && gifts.Count > 0)
            {
                var strProvider = gifts[0].Provider;
                int strToSource = strBonus / 2;
                int strToAttacker = strBonus - strToSource;
                AccumulateBlockedSupport(mId, strProvider, strToSource);
                creditedSupport += strBonus;
                effectivePersonal += strToAttacker;
            }

            int vulnCredited = 0;
            if (totalVulnContribution > 0 && currentVulnMult > 1m)
            {
                decimal denom = currentVulnMult - 1m;
                decimal vulnShare = 0.5m / denom;
                decimal paperFrogShare = (HasPaperPhrog(attacker.Player) ? 0.25m : 0m) / denom;
                decimal debilitateMultBefore = HasPaperPhrog(attacker.Player) ? 1.75m : 1.5m;
                decimal debilitateShare = (currentVulnMult - debilitateMultBefore) / denom;

                int vulnPart = (int)Math.Round(totalVulnContribution * vulnShare);
                int paperFrogPart = (int)Math.Round(totalVulnContribution * paperFrogShare);
                int debilitatePart = (int)Math.Round(totalVulnContribution * debilitateShare);
                int remainder = (int)totalVulnContribution - vulnPart - paperFrogPart - debilitatePart;

                effectivePersonal += paperFrogPart + remainder;

                if (vulnPart > 0 && _debuffQueues.TryGetValue(mId, out var pq) &&
                    pq.TryGetValue("vulnerable", out var vq) && vq.Count > 0)
                {
                    var vulnApplier = vq[0].Applier;
                    if (vulnApplier != attacker.Player)
                    {
                        int vulnToSource = vulnPart / 2;
                        int vulnToAttacker = vulnPart - vulnToSource;
                        AccumulateBlockedSupport(mId, vulnApplier, vulnToSource);
                        effectivePersonal += vulnToAttacker;
                        creditedSupport += vulnPart;
                    }
                    else
                        effectivePersonal += vulnPart;
                }
                else if (vulnPart > 0)
                    effectivePersonal += vulnPart;

                if (debilitatePart > 0 && _debilitateAppliers.TryGetValue(mId, out var debApplier) && debApplier != null && debApplier != attacker.Player)
                {
                    int debToSource = debilitatePart / 2;
                    int debToAttacker = debilitatePart - debToSource;
                    AccumulateBlockedSupport(mId, debApplier, debToSource);
                    effectivePersonal += debToAttacker;
                    creditedSupport += debilitatePart;
                }
                else if (debilitatePart > 0)
                    effectivePersonal += debilitatePart;

                vulnCredited = vulnPart + paperFrogPart + debilitatePart + remainder;
            }

            float personalRatio = final_Actual > 0 ? (float)final_NoSupp / final_Actual : 1f;
            int supportBonusTotal = effectiveTotal - (int)Math.Floor(effectiveTotal * personalRatio);
            int remainingSupport = Math.Max(0, supportBonusTotal - creditedSupport - vulnCredited);
            if (remainingSupport > 0)
            {
                var multApplier = GetMultiplierApplier(mId);
                if (multApplier != null && multApplier != attacker.Player)
                {
                    int multToSource = remainingSupport / 2;
                    int multToAttacker = remainingSupport - multToSource;
                    AccumulateBlockedSupport(mId, multApplier, multToSource);
                    effectivePersonal += multToAttacker;
                }
                else
                    effectivePersonal += remainingSupport;
            }

            AccumulateBlockedPersonal(mId, attacker.Player, effectivePersonal);
        }

        // ==========================================
        // 模块 2：生存与保护
        // ==========================================
        public void ProcessMonsterAttack(Creature monster, Creature victim, int dmgWithCurrentStr, int hitCount)
        {
            if (monster == null || victim?.Player == null) return;
            uint mId = GetCombatIdSafe(monster);
            
            // 1. 找出怪物被削了多少力量（累加所有层数）
            int reducedStr = 0;
            if (_strDebuffQueues.TryGetValue(mId, out var strDebuffs) && strDebuffs.Count > 0) 
                reducedStr = strDebuffs.Sum(d => d.Amount);
            
            int originalBaseDmg = dmgWithCurrentStr + reducedStr;
            
            bool v = victim.HasPower<VulnerablePower>();
            bool intangible = victim.HasPower<IntangiblePower>();
            decimal wMult = GetWeakMultiplier(monster, victim);
            
            // 2. 完全没被减力/虚弱的伤害（用于减力归属）
            int dmgNoDebuff = v ? (int)Math.Floor(originalBaseDmg * 1.5m) : originalBaseDmg;
            if (intangible) dmgNoDebuff = 1;
            
            // 3. 实际造成的伤害（含虚弱/纸鹤/摧残）
            int dmgActual = v ? (int)Math.Floor(dmgWithCurrentStr * 1.5m) : dmgWithCurrentStr;
            dmgActual = (int)Math.Floor(dmgActual * wMult);
            if (intangible) dmgActual = 1;
            
            int savedHpBase = (dmgNoDebuff - dmgActual) * hitCount;

            // 计算当前仍然存活的玩家数量，用于 AOE 下“按存活人数-1”缩放庇护，避免过度记分
            int alivePlayers = 1;
            try
            {
                var cs = monster.CombatState;
                if (cs != null)
                    alivePlayers = Math.Max(1, cs.Players.Count(p => p != null && p.Creature != null && p.Creature.CurrentHp > 0));
            }
            catch
            {
                alivePlayers = 1;
            }

            decimal weakScale = alivePlayers > 1 ? (alivePlayers - 1) / (decimal)alivePlayers : 1m;

            // 分发减力/虚弱保护分（基础值：每段削力 * hitCount）
            int strSavedBase = reducedStr * hitCount;
            int weakSavedBase = Math.Max(0, savedHpBase - strSavedBase);

            if (reducedStr > 0 && strSavedBase > 0 && alivePlayers >= 1 && strDebuffs != null && strDebuffs.Count > 0)
            {
                int totalLayers = strDebuffs.Sum(d => d.Amount);
                if (totalLayers > 0)
                {
                    decimal totalPrevent = reducedStr * hitCount * Math.Max(0, alivePlayers - 1);
                    decimal totalSelfBlock = reducedStr * hitCount;

                    foreach (var debuff in strDebuffs)
                    {
                        if (debuff?.Applier == null || debuff.Amount <= 0) continue;

                        var applier = debuff.Applier;
                        var stats = GetOrCreateStats(applier);

                        decimal ratio = debuff.Amount / (decimal)totalLayers;
                        decimal personalPrevent = totalPrevent * ratio;
                        decimal personalSelfBlock = totalSelfBlock * ratio;

                        stats.DamagePrevented += personalPrevent;
                        stats.SelfBlock += personalSelfBlock;
                        NotifyGodotUI(stats.PlayerName);

                        GD.Print($"[DPS][StrDebuff][Prevent] monster={monster.Name} victim={victim.Name} applier={applier.Character.Id.Entry} " +
                                 $"alivePlayers={alivePlayers} reducedStr={reducedStr} hitCount={hitCount} " +
                                 $"totalLayers={totalLayers} personalLayers={debuff.Amount} ratio={ratio:F3} " +
                                 $"totalPrevent={totalPrevent} personalPrevent={personalPrevent} " +
                                 $"totalSelfBlock={totalSelfBlock} personalSelfBlock={personalSelfBlock}");
                        MegaCrit.Sts2.Core.Logging.Log.Info(
                            $"[DPS][StrDebuff][Prevent] monster={monster.Name} victim={victim.Name} applier={applier.Character.Id.Entry} " +
                            $"alivePlayers={alivePlayers} reducedStr={reducedStr} hitCount={hitCount} " +
                            $"totalLayers={totalLayers} personalLayers={debuff.Amount} ratio={ratio:F3} " +
                            $"totalPrevent={totalPrevent} personalPrevent={personalPrevent} " +
                            $"totalSelfBlock={totalSelfBlock} personalSelfBlock={personalSelfBlock}");
                    }
                }
            }
            
            // 防护端边际归属：虚弱/纸鹤/摧残 按“额外减少的伤害”分给施加者
            if (weakSavedBase > 0 && wMult < 1m && weakScale > 0m)
            {
                decimal baseDmgBeforeWeak = wMult > 0 ? (decimal)(dmgActual * hitCount) / wMult : (dmgActual * hitCount);
                decimal totalPrevented = baseDmgBeforeWeak - (dmgActual * hitCount);
                bool hasPaperKrane = HasPaperKrane(victim.Player);
                bool hasDebilitate = monster.GetPower<DebilitatePower>() != null;

                decimal weakApplierPart = baseDmgBeforeWeak * 0.25m;  // 基础虚弱 1 -> 0.75
                if (hasPaperKrane) weakApplierPart += baseDmgBeforeWeak * 0.15m;  // 纸鹤 0.75 -> 0.6
                decimal debilitatePart = hasDebilitate ? baseDmgBeforeWeak * (hasPaperKrane ? 0.4m : 0.25m) : 0m;

                int weakPartInt = (int)Math.Round(weakApplierPart * weakScale);
                int debilitatePartInt = (int)Math.Round(debilitatePart * weakScale);

                if (weakPartInt > 0 && _debuffQueues.TryGetValue(mId, out var pq) && pq.TryGetValue("weak", out var wq) && wq.Count > 0)
                {
                    var weakApplier = wq[0].Applier;
                    var stats = GetOrCreateStats(weakApplier);
                    stats.DamagePrevented += weakPartInt;
                    GD.Print($"[DPS][Weak][Prevent] monster={monster.Name} victim={victim.Name} applier={weakApplier.Character.Id.Entry} weakPart={weakPartInt} (marginal)");
                    NotifyGodotUI(stats.PlayerName);
                }

                if (debilitatePartInt > 0 && _debilitateAppliers.TryGetValue(mId, out var debApplier) && debApplier != null)
                {
                    var debStats = GetOrCreateStats(debApplier);
                    debStats.DamagePrevented += debilitatePartInt;
                    GD.Print($"[DPS][Debilitate][Prevent] monster={monster.Name} victim={victim.Name} applier={debApplier.Character.Id.Entry} part={debilitatePartInt}");
                    NotifyGodotUI(debStats.PlayerName);
                }
            }
        }

        // ==========================================
        // 模块 3：状态双轨制 (毒 / 灾厄 FIFO 截断)
        // ==========================================
        public void TrackStatus(Creature target, string type, Player applier, int amount)
        {
            if (target == null || applier == null || amount <= 0) return;
            uint mId = GetCombatIdSafe(target);
            if (mId == 0) return;

            if (!_statusQueues.ContainsKey(mId)) _statusQueues[mId] = new();
            if (!_statusQueues[mId].ContainsKey(type)) _statusQueues[mId][type] = new List<StatusLayer>();

            _statusQueues[mId][type].Add(new StatusLayer { Provider = applier, Stacks = amount });

            // 记录名义层数
            var stats = GetOrCreateStats(applier);
            if (type == "poison") stats.NominalPoisonStacks += amount;
            if (type == "doom") stats.NominalDoomStacks += amount;
        }

        public void ProcessStatusEffectiveDamage(uint monsterId, string type, int actualDamageDealt)
        {
            if (!_statusQueues.TryGetValue(monsterId, out var types) || !types.TryGetValue(type, out var queue)) return;

            if (type == "poison")
            {
                ProcessPoisonDamage(monsterId, queue, actualDamageDealt);
                return;
            }

            int remainingEffective = actualDamageDealt;
            foreach (var layer in queue)
            {
                if (remainingEffective <= 0) break;
                int contribution = Math.Min(remainingEffective, layer.Stacks);

                var stats = GetOrCreateStats(layer.Provider);
                if (type == "doom") stats.EffectiveDoomDamage += contribution;

                remainingEffective -= contribution;
            }
        }

        /// <summary>中毒伤害：第 1 次触发全给上毒的人；第 2 次起为触媒额外触发。额外伤害一半给触媒持有者（辅伤），一半给上毒的人（毒伤/直伤）。</summary>
        private void ProcessPoisonDamage(uint monsterId, List<StatusLayer> queue, int actualDamageDealt)
        {
            bool isExtraTick = _poisonTickIndexInPhase >= 1;
            int toPoisonAppliers = actualDamageDealt;
            int toAccelerantHolder = 0;
            Player? accelerantHolder = null;

            if (isExtraTick && _accelerantHoldersOrder.Count > 0)
            {
                int extraIndex = _poisonTickIndexInPhase - 1;
                int holderIndex = extraIndex % _accelerantHoldersOrder.Count;
                accelerantHolder = _accelerantHoldersOrder[holderIndex];
                toAccelerantHolder = actualDamageDealt / 2;
                toPoisonAppliers = actualDamageDealt - toAccelerantHolder; // 对半分，余数给上毒
            }

            // 触媒额外伤害：一半给触媒持有者（辅伤），一半并入上毒者毒伤
            int accelerantToSource = toAccelerantHolder / 2;
            int accelerantToDealer = toAccelerantHolder - accelerantToSource;
            int totalToPoisonQueue = toPoisonAppliers + accelerantToDealer;

            int remainingEffective = totalToPoisonQueue;
            foreach (var layer in queue)
            {
                if (remainingEffective <= 0) break;
                int contribution = Math.Min(remainingEffective, layer.Stacks);

                var stats = GetOrCreateStats(layer.Provider);
                stats.EffectivePoisonDamage += contribution;
                NotifyGodotUI(stats.PlayerName);

                remainingEffective -= contribution;
            }

            if (toAccelerantHolder > 0 && accelerantHolder != null)
            {
                var accStats = GetOrCreateStats(accelerantHolder);
                accStats.SupportDamageDealt += accelerantToSource;
                NotifyGodotUI(accStats.PlayerName);
                GD.Print($"[DPS][Accelerant][Poison] tickIndex={_poisonTickIndexInPhase} holder={accelerantHolder.Character.Id.Entry} toSource={accelerantToSource} toDealer={accelerantToDealer} toPoisonAppliers={toPoisonAppliers}");
                MegaCrit.Sts2.Core.Logging.Log.Info($"[DPS][Accelerant][Poison] tickIndex={_poisonTickIndexInPhase} holder={accelerantHolder.Character.Id.Entry} toSource={accelerantToSource} toDealer={accelerantToDealer} toPoisonAppliers={toPoisonAppliers}");
            }

            _poisonTickIndexInPhase++;
        }

        // ==========================================
        // 模块 4：护盾自保优先制
        // ==========================================
        public void RecordBlockGained(Player giver, Player receiver, int amount)
        {
            string key = receiver.Character.Id.Entry;
            if (!_shieldPools.ContainsKey(key)) _shieldPools[key] = new List<BlockLayer>();
            bool isSelf = (giver == receiver);
            
            // 调试：记录加盾来源和去向
            GD.Print($"[DPS][BlockGain] giver={giver.Character.Id.Entry} "
                + $"receiver={receiver.Character.Id.Entry} amount={amount} self={isSelf}");

            // 加入千层饼
            _shieldPools[key].Add(new BlockLayer { Provider = giver, Amount = amount, IsSelf = isSelf });

            // 记录名义护盾与友盾
            var stats = GetOrCreateStats(giver);
            stats.NominalBlock += amount;
            if (!isSelf) stats.AllyBlockGiven += amount;

            // ========= 希望灯塔 (Beacon of Hope) 识别逻辑 =========
            string receiverId = receiver.Character.Id.Entry;

            // Step 1：灯塔持有者自己获得护盾，记录为可能的触发源
            if (isSelf && _beaconOwners.Contains(receiverId))
            {
                _lastBeaconTriggerPlayer = receiver;
                _lastBeaconTriggerBlock = amount;
                return;
            }

            // Step 2：随后队友获得护盾，且数值约等于触发源护盾的一半，视为灯塔被动给的护盾
            if (_lastBeaconTriggerPlayer != null && receiver != _lastBeaconTriggerPlayer && amount > 0)
            {
                int triggerBlock = _lastBeaconTriggerBlock;

                // 简单一半判定：amount * 2 == triggerBlock（如有需要可放宽容差）
                if (amount * 2 == triggerBlock)
                {
                    var beaconStats = GetOrCreateStats(_lastBeaconTriggerPlayer);
                    beaconStats.SupportBlock += amount;

                    GD.Print($"[DPS][Beacon] owner={_lastBeaconTriggerPlayer.Character.Id.Entry} "
                        + $"receiver={receiver.Character.Id.Entry} extra_block={amount}");

                    // 本次识别完成后清空记录，避免误判后续事件
                    _lastBeaconTriggerPlayer = null;
                    _lastBeaconTriggerBlock = 0;
                }
            }
        }

        public void ProcessBlockConsumption(Player victim, int damageBlocked)
        {
            string key = victim.Character.Id.Entry;
            if (!_shieldPools.TryGetValue(key, out var pool)) return;

            // 核心排序：先把自己的盾挪到最前面抵消，队友的盾排后面
            var sortedPool = pool.OrderByDescending(l => l.IsSelf).ToList();
            int remaining = damageBlocked;

            GD.Print($"[DPS][BlockConsume] victim={victim.Character.Id.Entry} "
                + $"blocked={damageBlocked} layers={sortedPool.Count}");

            foreach (var layer in sortedPool)
            {
                if (remaining <= 0) break;
                int consumed = Math.Min(remaining, layer.Amount);
                
                // 记录有效护盾：区分自保与救人
                var providerStats = GetOrCreateStats(layer.Provider);
                if (layer.IsSelf)
                {
                    providerStats.SelfBlock += consumed;
                }
                else
                {
                    providerStats.SupportBlock += consumed;
                }

                GD.Print($"[DPS][BlockConsume]   provider={layer.Provider.Character.Id.Entry} "
                    + $"isSelf={layer.IsSelf} consumed={consumed} "
                    + $"layer_before={layer.Amount + consumed} layer_after={layer.Amount - consumed}");
                
                layer.Amount -= consumed;
                remaining -= consumed;
            }
            
            // 清理已耗尽的层
            pool.RemoveAll(l => l.Amount <= 0);
        }

        public void ClearBlocksAtTurnEnd() => _shieldPools.Clear();

        /// <summary>记录本次打在怪物护盾上的“待结算直伤”总量（已按乘区拆分，不含辅伤）。</summary>
        public void RecordMonsterBlockDamage(Creature monster, Player attacker, int amount)
        {
            if (monster == null || attacker == null || amount <= 0) return;
            uint mId = GetCombatIdSafe(monster);
            if (mId == 0) return;

            if (!_monsterBlockDamage.TryGetValue(mId, out var map))
            {
                map = new System.Collections.Generic.Dictionary<Player, BlockDamagePool>();
                _monsterBlockDamage[mId] = map;
            }

            if (!map.TryGetValue(attacker, out var pool))
            {
                pool = new BlockDamagePool();
                map[attacker] = pool;
            }
            pool.Personal += amount;
        }

        /// <summary>当怪物护盾从 &gt;0 变为 0 时，将累计打盾“待结算直伤 / 辅伤”一次性计入各自直伤 / 辅伤。</summary>
        public void FlushMonsterBlockDamageOnBreak(Creature monster)
        {
            if (monster == null) return;
            uint mId = GetCombatIdSafe(monster);
            if (mId == 0) return;

            if (!_monsterBlockDamage.TryGetValue(mId, out var map) || map.Count == 0)
                return;

            foreach (var kvp in map)
            {
                var player = kvp.Key;
                var pool = kvp.Value;
                var stats = GetOrCreateStats(player);

                if (pool.Personal > 0)
                    stats.DirectDamageDealt += pool.Personal;
                if (pool.Support > 0)
                    stats.SupportDamageDealt += pool.Support;

                if (pool.Personal > 0 || pool.Support > 0)
                    NotifyGodotUI(stats.PlayerName);
            }

            _monsterBlockDamage.Remove(mId);
        }

        // ==========================================
        // 模块 5：资源辅助与其他基础管理
        // ==========================================
        public void SettleCombatAndCalculateMVPs()
        {
            if (_combatStats.Count == 0) return;

            int playerCount = Math.Max(1, _combatStats.Count);

            // 1. 使用三条能量条对应的贡献之和作为“总贡献”，选出最高者作为 MVP
            decimal maxTotal = 0m;
            foreach (var s in _combatStats.Values)
            {
                decimal total = s.GetDamageScore()
                               + s.GetProtectionScore(playerCount)
                               + s.GetSupportScore();
                if (total > maxTotal)
                    maxTotal = total;
            }

            // 2. 本场战斗每人 rting：个人本场总 raw / 标准单位（非零和）
            float standardUnit = GetStandardUnit();
            foreach (var combatStats in _combatStats.Values)
            {
                decimal total = combatStats.GetDamageScore()
                                 + combatStats.GetProtectionScore(playerCount)
                                 + combatStats.GetSupportScore();
                float combatRting = 1.0f;
                if (standardUnit > 0.0f && total >= 0m)
                    combatRting = (float)total / standardUnit;
                if (!_combatRtingHistory.ContainsKey(combatStats.PlayerName))
                    _combatRtingHistory[combatStats.PlayerName] = new List<float>();
                _combatRtingHistory[combatStats.PlayerName].Add(combatRting);
            }
            _combatRoomCount++;
            // 每场战斗结算后立刻持久化，避免 SL/重启导致清零
            TrySavePersistentRunRting();

            // 3. 评选 MVP 并归档
            foreach (var combatStats in _combatStats.Values)
            {
                // 先清零本局各类 MVP 标记
                combatStats.MvpDamageCount = 0;
                combatStats.MvpSupportCount = 0;
                combatStats.MvpProtectionCount = 0;
                combatStats.MvpResourceCount = 0;

                decimal total = combatStats.GetDamageScore()
                                 + combatStats.GetProtectionScore(playerCount)
                                 + combatStats.GetSupportScore();

                // 谁三条能量条加起来的贡献最高，谁就是本局 MVP
                if (maxTotal > 0m && total == maxTotal)
                {
                    combatStats.MvpDamageCount = 1;     // 复用为“总 MVP” 计数
                }

                // 并入总账
                if (!_runStats.TryGetValue(combatStats.PlayerName, out var runStats))
                {
                    runStats = new PlayerStatsData { PlayerName = combatStats.PlayerName };
                    _runStats[combatStats.PlayerName] = runStats;
                }
                runStats.AddCombatStats(combatStats);
            }
            PrintSummary(); // 打印本局
            _inCombat = false;
            _combatStats.Clear();
        }

        /// <summary>战斗开始：清空本局数据并进入战斗状态，并根据当前战斗计算 UI 阈值和初始化 UI。</summary>
        public void OnCombatStart(CombatState? combatState)
        {
            // 每次进战斗尝试加载一次权重（缺字段回退默认；失败则继续用默认）
            TryLoadWeightsOnce();
            _inCombat = true;
            _combatStats.Clear();
            _debuffQueues.Clear();
            _debilitateAppliers.Clear();
            _combatIdCache.Clear();
            _statusQueues.Clear();
            _strDebuffQueues.Clear();
            _strengthGifts.Clear();
            _energyAllowancePool.Clear();
            _shieldPools.Clear();
            _cardWatermarks.Clear();
            _monsterBlockDamage.Clear();
            _petSummonSponsor.Clear();
            _drawSponsors.Clear();
            _accelerantHoldersOrder.Clear();
            _accelerantStacks.Clear();
            _poisonTickIndexInPhase = 0;
            _teamTotalRawValue = 0m;
            _teamTotalEnergySpent = 0m;
            _cumulativeIntentDamage = 0;
            _lastIntentAccumulatedTurn = -1;
            // 清空 Shackle 实验追踪
            ShackleBaselineTracker.Instance.ClearAll();
            // 不在此重置 _envWeight，由 Hook.BeforeCombatStart 按房间类型设置（普通 1.0 / 精英 1.05 / Boss 1.1）
            GD.Print($"[DPS-Debug][C#] OnCombatStart 完成，当前 _envWeight={_envWeight}（由 Hook 在战斗前设置）");
            _currentCombatState = combatState;
            _unweightedRawByPlayer.Clear();
            _timeWeightedRawByPlayer.Clear();

            // 默认阈值，避免极端情况下为 0（具体数值会在下方根据战斗态势重算）
            float offense = 100f;
            float defense = 75f;
            float support = 20f;
            int playerCount = 0;

            if (combatState != null)
            {
                try
                {
                    int totalEnemyMaxHp = 0;
                    int enemyCount = 0;
                    foreach (var enemy in combatState.Enemies)
                    {
                        if (enemy == null) continue;
                        enemyCount++;
                        totalEnemyMaxHp += enemy.MaxHp;
                    }

                    int totalPlayerHp = 0;
                    foreach (var creature in combatState.GetCreaturesOnSide(CombatSide.Player))
                    {
                        if (creature == null || !creature.IsPlayer) continue;
                        playerCount++;
                        totalPlayerHp += creature.CurrentHp;
                    }

                    if (playerCount > 0)
                    {
                        // 1. 进攻阈值：怪物总血量均摊（平均每人刚好 1 圈）
                        _offenseThreshold = Math.Max(50f, (float)totalEnemyMaxHp / playerCount);
                        
                        // 2. 防守阈值：【防通胀修复】与全队总血量直接绑定
                        // 理由：4人局群盾收益极高，阈值必须随人数扩大。0.4 倍全队血量能有效压制大风车现象。
                        _defenseThreshold = Math.Max(40f, totalPlayerHp * 0.4f);
                        
                        // 3. 辅助阈值：基准 40 分 * 人数
                        // 理由：1费=15分，4人局(160阈值)需要发 10 费或 20 张牌才能满管，含金量对齐 DPS。
                        _supportThreshold = Math.Max(30f, playerCount * 40f);
                    }
                }
                catch (Exception ex)
                {
                    GD.PrintErr($"DPSLedger.OnCombatStart: failed to compute thresholds. Exception: {ex}");
                }
            }
            _playerCountForCurrentCombat = Math.Max(1, playerCount);

            // 将局部变量与实际阈值对齐，避免日志始终显示默认值 100/75/20
            offense = _offenseThreshold;
            defense = _defenseThreshold;
            support = _supportThreshold;

            Log.Info($"[DPS] 战斗初始化 - 伤害阈值: {offense}, 防守阈值: {defense}, 支援阈值: {support}");

            // 新战斗：立即为所有玩家推送一帧全 0 数据，让 UI 立刻出现并清空能量条
            if (combatState != null)
            {
                foreach (var player in combatState.Players)
                {
                    if (player == null) continue;

                    var stats = GetOrCreateStats(player);

                    stats.DirectDamageDealt       = 0;
                    stats.SupportDamageDealt      = 0;
                    stats.NominalPoisonStacks     = 0;
                    stats.EffectivePoisonDamage   = 0;
                    stats.NominalDoomStacks       = 0;
                    stats.EffectiveDoomDamage     = 0;
                    stats.DamagePrevented         = 0;
                    stats.NominalBlock            = 0;
                    stats.AllyBlockGiven          = 0;
                    stats.SelfBlock               = 0;
                    stats.SupportBlock            = 0;
                    stats.InterceptedDamage       = 0;
                    stats.NominalEnergyProvided   = 0;
                    stats.EffectiveEnergyProvided = 0;
                    stats.TotalCardsDrawnForTeam  = 0;

                    NotifyGodotUI(stats.PlayerName);
                }
            }
        }

        // ==========================================
        // 衍生牌水印追踪
        // ==========================================
        public void WatermarkCard(CardModel card, Player creator)
        {
            if (card != null && creator != null) _cardWatermarks[card] = creator;
        }

        public Player? GetCardTrueCreator(CardModel card)
        {
            if (card == null) return null;
            return _cardWatermarks.TryGetValue(card, out var creator) ? creator : card.Owner;
        }

        public void RecordEnergyAllowance(Player provider, Player receiver, int amount)
        {
            if (provider == null || receiver == null || amount <= 0) return;
            // 自己给自己的能量不计入“资源辅助”评分
            if (provider == receiver) return;
            string rId = receiver.Character.Id.Entry;

            if (!_energyAllowancePool.ContainsKey(rId)) 
                _energyAllowancePool[rId] = new List<ResourceGift>();
            
            _energyAllowancePool[rId].Add(new ResourceGift { Provider = provider, Amount = amount });

            GetOrCreateStats(provider).NominalEnergyProvided += amount;
        }

        public void ProcessEnergyConsumption(Player player, int cost)
        {
            if (player == null || cost <= 0) return;
            string pId = player.Character?.Id?.Entry ?? "";
            if (string.IsNullOrEmpty(pId)) return;
            
            // 数据同步：直接读取游戏引擎的水位（防御性判空）
            var pcs = player.PlayerCombatState;
            if (pcs == null) return;
            int currentTotal = pcs.Energy; 

            // 一进入函数就累加全队能耗（所有 LoseEnergy，都算）
            _teamTotalEnergySpent += cost;

            // 若当前没有任何补助记录，则只更新总能耗即可
            if (!_energyAllowancePool.TryGetValue(pId, out var allowance) || allowance.Count == 0) return;

            int totalAllowance = allowance.Sum(a => a.Amount);
            // 核心算法：算出“自有资金”
            int ownEnergy = Math.Max(0, currentTotal - totalAllowance);

            // 如果消费超过了自有资产，说明透支了补助
            if (cost > ownEnergy)
            {
                int remainingToSettle = cost - ownEnergy; 
                string receiverId = player.Character?.Id?.Entry ?? "unknown";
                GD.Print($"[DPS][EnergyUse] receiver={receiverId} cost={cost} own={ownEnergy} allowance={totalAllowance} toSettle={remainingToSettle}");

                // FIFO 核销
                for (int i = 0; i < allowance.Count && remainingToSettle > 0; i++)
                {
                    int consumed = Math.Min(remainingToSettle, allowance[i].Amount);
                    if (consumed <= 0) continue;

                    var provider = allowance[i].Provider;
                    var stats = GetOrCreateStats(provider);
                    stats.EffectiveEnergyProvided += consumed;
                    // 只要实际消耗到了你的补助，都视作“救急能量”
                    stats.ClutchEnergyProvided += consumed;

                    GD.Print($"[DPS][EnergyUse] sponsor={provider.Character.Id.Entry} receiver={player.Character.Id.Entry} consumed={consumed} remainingToSettle={remainingToSettle - consumed}");

                    allowance[i].Amount -= consumed;
                    remainingToSettle -= consumed;
                }
                
                allowance.RemoveAll(a => a.Amount <= 0);
            }
        }

        public void ClearWastedEnergy(Player p)
        {
            string pId = p.Character.Id.Entry;
            if (_energyAllowancePool.ContainsKey(pId)) _energyAllowancePool[pId].Clear();
        }

        public void TrackDebuff(Creature target, string type, Player applier, int amount)
        {
            if (target == null || applier == null || amount <= 0) return;
            uint mId = GetCombatIdSafe(target);
            if (mId == 0) return;
            if (!_debuffQueues.ContainsKey(mId)) _debuffQueues[mId] = new();
            if (!_debuffQueues[mId].ContainsKey(type)) _debuffQueues[mId][type] = new List<DebuffStack>();
            _debuffQueues[mId][type].Add(new DebuffStack { Applier = applier, Amount = amount });
        }

        public void TrackStrengthGift(Player provider, Player receiver, int amount)
        {
            if (provider == receiver) return;
            string rId = receiver.Character.Id.Entry;
            if (!_strengthGifts.ContainsKey(rId)) _strengthGifts[rId] = new List<ResourceGift>();
            _strengthGifts[rId].Add(new ResourceGift { Provider = provider, Amount = amount });
        }

        public void TrackStrengthDebuff(Creature monster, Player applier, int amount)
        {
            if (monster == null || applier == null) return;
            uint mId = GetCombatIdSafe(monster);
            if (mId == 0) return;
            if (!_strDebuffQueues.ContainsKey(mId)) _strDebuffQueues[mId] = new List<DebuffStack>();
            _strDebuffQueues[mId].Add(new DebuffStack { Applier = applier, Amount = amount });
            GD.Print($"[DPS][StrDebuff][Track] monster={monster.Name} applier={applier.Character.Id.Entry} amount={amount} mId={mId}");
        }

        /// <summary>
        /// 标准单位：当前战斗中所有怪物 MaxHp 与“从战斗开始累计到当前为止的全场意图总伤害（吃 debuff 后）”相加，
        /// 然后除以玩家数 Math.Max(1, _combatStats.Count)。
        /// 用作“及格线”，非零和：每个人只看自己效率 / 标准单位。
        /// </summary>
        private float GetStandardUnit()
        {
            try
            {
                if (_currentCombatState == null)
                    return 100f;

                // 分母：以当前战斗中有统计数据的玩家人数为准（零则退回 1）
                int playerCountStats = Math.Max(1, _combatStats.Count);

                float totalHp = 0f;

                // 1. 敌人最大生命总和
                foreach (var enemy in _currentCombatState.Enemies)
                {
                    try
                    {
                        if (enemy == null) continue;
                        totalHp += Math.Max(0, enemy.MaxHp);
                    }
                    catch
                    {
                        // 单个敌人取血量失败时跳过该敌人
                    }
                }

                // 2. 未吃 debuff 的“本回合”全场意图总伤害（仅用于 Debug）
                int intentTotalNoDebuff = 0;
                // 3. 吃 debuff 后的“本回合”全场意图总伤害（用于累积到 _cumulativeIntentDamage）
                int intentTotalWithDebuff = 0;

                try
                {
                    // 与 NCreature.RefreshIntents 一致的 targets：全体玩家 Creature
                    var targets = _currentCombatState.Players
                        .Where(p => p != null && p.Creature != null)
                        .Select(p => p.Creature)
                        .ToList();

                    foreach (var enemy in _currentCombatState.Enemies)
                    {
                        if (enemy == null || enemy.Monster == null)
                            continue;

                        foreach (var intent in enemy.Monster.NextMove.Intents)
                        {
                            if (intent is MegaCrit.Sts2.Core.MonsterMoves.Intents.AttackIntent atk &&
                                atk.DamageCalc != null)
                            {
                                decimal single = 0m;
                                try
                                {
                                    single = atk.DamageCalc.Invoke();
                                }
                                catch
                                {
                                    // 若单个意图伤害计算失败，仅跳过该意图
                                    continue;
                                }

                                int repeats = atk.Repeats;
                                if (repeats <= 0) repeats = 1;
                                int contrib = (int)Math.Max(0m, single) * repeats;
                                intentTotalNoDebuff += contrib;

                                // 吃 debuff 后的官方意图总伤害（包含虚弱/易伤等）
                                try
                                {
                                    int withDebuff = atk.GetTotalDamage(targets, enemy);
                                    if (withDebuff > 0)
                                        intentTotalWithDebuff += withDebuff;
                                }
                                catch
                                {
                                    // 单个意图计算失败则忽略
                                }
                            }
                        }
                    }
                }
                catch (Exception exIntent)
                {
                    GD.PrintErr($"[DPS][StandardUnit] 统计意图总伤害失败（使用未吃 debuff 的 DamageCalc），Exception: {exIntent}");
                }

                // 将本回合“裸伤害意图”累加进“战斗以来累积意图总伤害”
                // 使用 intentTotalNoDebuff：未吃 debuff / 虚弱 等前的官方基础意图
                if (intentTotalNoDebuff > 0 && _currentTurnIndex != _lastIntentAccumulatedTurn)
                {
                    _cumulativeIntentDamage += intentTotalNoDebuff;
                    _lastIntentAccumulatedTurn = _currentTurnIndex;
                }

                // 分子：怪物总血量 + 累积意图总伤害
                float rawTotal = totalHp + _cumulativeIntentDamage;
                float perPlayer = rawTotal / Math.Max(1, playerCountStats);
                // 只做防止除零的兜底，不再强制拉高到 100
                if (perPlayer <= 0f)
                    perPlayer = 1f;

                GD.Print($"[DPS][StandardUnit] totalHp={totalHp:F0} intentNoDebuff_turn={intentTotalNoDebuff} intentWithDebuff_turn={intentTotalWithDebuff} " +
                         $"intent_cumulative={_cumulativeIntentDamage} playerCountStats={playerCountStats} => StandardUnit={perPlayer:F1}");

                return perPlayer;
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[DPS][StandardUnit] 计算失败，使用默认 100. Exception: {ex}");
                return 100f;
            }
        }

        /// <summary>
        /// 临时减力核销：在怪物力量恢复时，按 FIFO 从 _strDebuffQueues 中扣除对应层数。
        /// recoveredAmount 为本次恢复的力量层数（正数）。
        /// </summary>
        public void RemoveStrengthDebuffCredit(Creature monster, int recoveredAmount)
        {
            if (monster == null || recoveredAmount <= 0) return;
            uint mId = GetCombatIdSafe(monster);
            if (mId == 0) return;
            if (!_strDebuffQueues.TryGetValue(mId, out var queue) || queue.Count == 0) return;

            int remaining = recoveredAmount;
            for (int i = 0; i < queue.Count && remaining > 0; i++)
            {
                var stack = queue[i];
                int use = Math.Min(stack.Amount, remaining);
                stack.Amount -= use;
                remaining -= use;

                if (stack.Amount <= 0)
                {
                    queue.RemoveAt(i);
                    i--;
                }
            }

            if (queue.Count == 0)
                _strDebuffQueues.Remove(mId);

            GD.Print($"[DPS][StrDebuff][RemoveCredit] monster={monster.Name} recovered={recoveredAmount}");
        }

        // 回合结束，统一自然衰减所有 Debuff 和状态的第一层 (FIFO)
        // 修改点：显式跳过 "doom"，确保灾厄层数永久留存
        public void OnMonsterTurnEnd(Creature monster)
        {
            uint mId = GetCombatIdSafe(monster);
            if (mId == 0) return;

            // 1. 处理常规 Debuff (易伤 Vulnerable, 虚弱 Weak 等)
            if (_debuffQueues.TryGetValue(mId, out var dq))
            {
                foreach (var q in dq.Values) 
                {
                    if (q.Count > 0) 
                    {
                        q[0].Amount--; 
                        if (q[0].Amount <= 0) q.RemoveAt(0); 
                    }
                }
            }
            
            // 2. 处理状态 (Poison, Doom)
            if (_statusQueues.TryGetValue(mId, out var sq))
            {
                foreach (var kvp in sq)
                {
                    string statusType = kvp.Key;
                    var q = kvp.Value;

                    // 【核心逻辑】：如果状态类型是灾厄 (doom)，跳过衰减，直接进入下一个循环
                    if (statusType == "doom") continue;

                    // 否则 (如毒素 poison)，执行正常衰减
                    if (q.Count > 0) 
                    {
                        q[0].Stacks--; 
                        if (q[0].Stacks <= 0) q.RemoveAt(0); 
                    }
                }
            }
        }

        // ==========================================
        // 战报打印
        // ==========================================
        public void PrintSummary()
        {
            Console.WriteLine("\n========== [LWLA 本局战报 & MVP] ==========");
            int playerCount = Math.Max(1, _combatStats.Count);
            foreach (var s in _combatStats.Values)
            {
                string titles = (s.MvpDamageCount > 0 ? "[最佳输出] " : "") +
                    (s.MvpSupportCount > 0 ? "[最佳辅助] " : "") +
                    (s.MvpProtectionCount > 0 ? "[最佳保护] " : "") +
                    (s.MvpResourceCount > 0 ? "[资源白洞]" : "");
                Console.WriteLine($"[{s.PlayerName}] {titles}");
                Console.WriteLine($" > 输出分: {s.GetDamageScore()} | 防护分: {s.GetProtectionScore(playerCount)} | 辅助分: {s.GetSupportScore()}");
            }
        }

        public void PrintTotalRunSummary()
        {
            if (_runStats.Count == 0) return;
            Console.WriteLine("\n========== [LWLA 本局后总进度] ==========");
            int playerCount = Math.Max(1, _runStats.Count);
            foreach (var s in _runStats.Values)
            {
                Console.WriteLine($"[{s.PlayerName}] MVP 输出:{s.MvpDamageCount} 辅助:{s.MvpSupportCount} 保护:{s.MvpProtectionCount} 资源:{s.MvpResourceCount}");
                Console.WriteLine($" > 累计输出分: {s.GetDamageScore()} | 防护分: {s.GetProtectionScore(playerCount)} | 辅助分: {s.GetSupportScore()}");
            }
        }

        // ==========================================
        // 联机同步（预留）：需游戏提供 Mod 网络 API 后接入
        // ==========================================
        /// <summary>
        /// 战斗胜利时调用。若已设置 <see cref="MultiplayerBridge"/>，主机先广播本局数据再结算；
        /// 否则仅本地结算。
        /// </summary>
        public void OnCombatVictory()
        {
            if (MultiplayerBridge.IsAvailable && MultiplayerBridge.IsHost!())
            {
                string json = SerializeCombatStats();
                MultiplayerBridge.SendToAll!(json, true);
            }
            SettleCombatAndCalculateMVPs();
            PrintTotalRunSummary();

            // 战斗结束后清空召唤物归属表，避免跨战斗泄漏
            _minionOwners.Clear();
        }

        /// <summary>每回合结束时由主机广播当前本局数据，客户端仅覆盖不结算。</summary>
        public void BroadcastTurnSync()
        {
            if (!MultiplayerBridge.IsAvailable || !MultiplayerBridge.IsHost!()) return;
            string json = SerializeCombatStats();
            if (string.IsNullOrEmpty(json) || json == "[]") return;
            MultiplayerBridge.SendToAll!(json, false);
        }

        private string SerializeCombatStats()
        {
            var list = _combatStats.Values.ToList();
            return JsonSerializer.Serialize(list, PlayerStatsData.JsonOptions);
        }

        /// <summary>收到主机发来的本局数据（战斗胜利），覆盖后结算并打印。</summary>
        public void OnReceiveSyncedStats(string json)
        {
            var list = JsonSerializer.Deserialize<List<PlayerStatsData>>(json, PlayerStatsData.JsonOptions);
            if (list == null || list.Count == 0) return;
            _combatStats.Clear();
            foreach (var data in list)
                _combatStats[data.PlayerName] = data;
            SettleCombatAndCalculateMVPs();
            PrintTotalRunSummary();
        }

        /// <summary>收到主机发来的回合同步数据，仅覆盖本局数据，不结算不打印。</summary>
        public void OnReceiveTurnSync(string json)
        {
            var list = JsonSerializer.Deserialize<List<PlayerStatsData>>(json, PlayerStatsData.JsonOptions);
            if (list == null || list.Count == 0) return;
            _combatStats.Clear();
            foreach (var data in list)
                _combatStats[data.PlayerName] = data;
        }

        // ==========================================
        // Godot UI 同步桥：将当前某个玩家的统计推送给 DpsuiManager
        // ==========================================
        /// <summary>回合成长：从第 8 回合开始，线性成长到最高 1.1 倍，第 14 回合达到 1.1。</summary>
        private static decimal GetTurnIntensityFactor(int turnIndex)
        {
            if (turnIndex < 8) return 1.0m;      // 前 7 回合：无加成
            if (turnIndex >= 14) return 1.1m;    // 第 14 回合起封顶 1.1

            decimal t = (turnIndex - 8) / 6.0m;   // 第 8～13 回合共 6 步映射到 [0,1]，第 14 回合=1.1
            return 1.0m + 0.1m * t;               // 线性 1.0 → 1.1
        }

        /// <summary>回合结束时调用，刷新所有玩家的总局 rting 并推送到 UI。</summary>
        private void RefreshRunRtingAtTurnEnd()
        {
            var names = new List<string>();
            string source = "none";
            if (_currentCombatState != null)
            {
                foreach (var p in _currentCombatState.Players)
                    if (p != null)
                        names.Add(GetOrCreateStats(p).PlayerName);
                source = names.Count > 0 ? "CombatState.Players" : "CombatState_empty";
            }
            if (names.Count == 0 && _runStats.Count > 0)
            {
                names.AddRange(_runStats.Keys);
                source = "_runStats.Keys";
            }
            GD.Print($"[DPS-Debug][C#] RefreshRunRtingAtTurnEnd 玩家来源={source} 人数={names.Count} 名单=[{string.Join(", ", names)}]");
            if (names.Count == 0)
            {
                GD.Print("[DPS-Debug][C#] RefreshRunRtingAtTurnEnd 跳过：无玩家可刷新");
                return;
            }
            foreach (var name in names)
            {
                if (string.IsNullOrEmpty(name))
                {
                    GD.Print("[DPS-Debug][C#] RefreshRunRtingAtTurnEnd 跳过空名");
                    continue;
                }
                NotifyGodotUI(name, includeRunRting: true);
            }
            GD.Print($"[DPS-Rting][C#] 回合结束刷新总局 rting，已推送 {names.Count} 名玩家");
        }

        /// <param name="includeRunRting">为 true 时才计算并推送 RunRting（总局 rting 仅在回合结束刷新）。</param>
        public void NotifyGodotUI(string playerName, bool includeRunRting = false)
        {
            if (string.IsNullOrEmpty(playerName))
            {
                GD.Print("[DPS-Debug][C#] NotifyGodotUI 跳过：playerName 为空");
                return;
            }

            // 1. 选取数据源：优先使用本局战斗数据，其次是整场进度
            PlayerStatsData? stats = null;
            string statsSource = "";
            if (_combatStats.TryGetValue(playerName, out var combatStats))
            {
                stats = combatStats;
                statsSource = "CombatStats";
            }
            else if (_runStats.TryGetValue(playerName, out var runStats))
            {
                stats = runStats;
                statsSource = "RunStats";
            }

            if (stats == null)
            {
                GD.Print($"[DPS-Debug][C#] NotifyGodotUI 跳过：玩家 '{playerName}' 不在 _combatStats 也不在 _runStats");
                return;
            }
            GD.Print($"[DPS-Debug][C#] NotifyGodotUI 玩家={playerName} includeRunRting={includeRunRting} 数据源={statsSource}");

            try
            {
                // 2. 先根据当前战斗数据重算全队原始功勋与能效（不再重算阈值，阈值只在 OnCombatStart 固定一次）
                if (_currentCombatState != null && _combatStats.Count > 0)
                {
                    decimal totalRaw = 0m;
                    int playerCount = Math.Max(1, _currentCombatState.Players.Count(p => p != null));
                    foreach (var s in _combatStats.Values)
                    {
                        decimal d = s.GetDamageScore();
                        decimal p = s.GetProtectionScore(playerCount);
                        decimal u = s.GetSupportScore();
                        totalRaw += d + p + u;
                    }
                    _teamTotalRawValue = totalRaw;
                    GD.Print($"[DPS-Debug][C#] 动态能效刷新：TeamRawTotal={_teamTotalRawValue:F1} Off阈值={_offenseThreshold:F1} Def阈值={_defenseThreshold:F1} Sup阈值={_supportThreshold:F1}");
                }

                // 2. 获取当前 SceneTree 和 Godot 端的 DpsuiManager
                var tree = Engine.GetMainLoop() as SceneTree;
                if (tree == null)
                {
                    GD.PrintErr("DPSLedger.NotifyGodotUI: SceneTree is null.");
                    return;
                }

                var root = tree.Root;
                if (root == null || !root.HasNode("DpsuiManager"))
                {
                    // UI 可能尚未挂载，静默跳过
                    return;
                }

                Node uiManager = root.GetNode("DpsuiManager");
                if (uiManager == null)
                    return;

                GD.Print($"[C# -> Godot] 推送数据给 {playerName}");

                // 3. 统计当前总玩家数与死亡人数（用于影响力审计）
                int totalPlayers = _currentCombatState != null
                    ? _currentCombatState.Players.Count(p => p != null)
                    : Math.Max(1, _playerCountForCurrentCombat);
                int deadPlayers = 0;
                if (_currentCombatState != null)
                {
                    foreach (var p in _currentCombatState.Players)
                    {
                        if (p?.Creature != null && p.Creature.CurrentHp <= 0)
                            deadPlayers++;
                    }
                }

                // 4. 计算当前玩家的“未加权总贡献”和“时长加权总贡献”
                decimal damageScore = stats.GetDamageScore();
                decimal protectionScore = stats.GetProtectionScore(totalPlayers);
                decimal supportScore = stats.GetSupportScore();
                decimal currentRaw = damageScore + protectionScore + supportScore;

                string key = stats.PlayerName;
                if (!_unweightedRawByPlayer.TryGetValue(key, out var lastRaw))
                    lastRaw = 0m;
                decimal deltaRaw = currentRaw - lastRaw;
                if (deltaRaw < 0m) deltaRaw = 0m;
                _unweightedRawByPlayer[key] = currentRaw;

                decimal wIntensity = GetTurnIntensityFactor(_currentTurnIndex);
                if (!_timeWeightedRawByPlayer.TryGetValue(key, out var weighted))
                    weighted = 0m;
                weighted += deltaRaw * wIntensity;
                _timeWeightedRawByPlayer[key] = weighted;

                decimal teamWeightedTotal = 0m;
                foreach (var v in _timeWeightedRawByPlayer.Values)
                    teamWeightedTotal += v;

                GD.Print($"[DPS-Debug][C#] 时长加权 回合={_currentTurnIndex} wIntensity={wIntensity:F2} deltaRaw={deltaRaw} 个人加权={weighted:F1} 全队加权={teamWeightedTotal:F1}");

                // 4b. 总局 rting = 当前 run 内所有战斗房间的 rting 之和 / 当前 run 内战斗房间数量（仅回合结束时刷新）
                float runRting = 1.0f;
                var last3CombatRtings = new Godot.Collections.Array();
                if (includeRunRting)
                {
                    if (_combatRoomCount > 0 && _combatRtingHistory.TryGetValue(playerName, out var history) && history.Count > 0)
                    {
                        float sum = 0f;
                        foreach (var r in history) sum += r;
                        runRting = sum / history.Count;
                        // 最近三场（从新到旧：上一场、上上次、上上上次）
                        for (int i = history.Count - 1; i >= 0 && last3CombatRtings.Count < 3; i--)
                            last3CombatRtings.Add((float)history[i]);
                        GD.Print($"[DPS-Rting][C#] 总局 rting = 当前 run 内各场之和/房间数 | 玩家={playerName} 战斗数={history.Count} 和={sum:F2} => RunRting={runRting:F4}");
                    }
                    else
                    {
                        if (_combatRoomCount == 0)
                            GD.Print("[DPS-Rting][C#] 跳过 rting：尚无战斗房间，使用默认 1.0");
                        else if (!_combatRtingHistory.ContainsKey(playerName) || _combatRtingHistory[playerName].Count == 0)
                            GD.Print($"[DPS-Rting][C#] 跳过 rting：玩家 '{playerName}' 无战斗历史，使用默认 1.0");
                    }
                    GD.Print($"[DPS-Rting][C#] 推送 RunRting={runRting:F4} 给 Godot");
                }

                // 5. 构造 Godot Dictionary（键名必须与 GDScript 对齐）
                var dict = new Godot.Collections.Dictionary<string, Variant>
                {
                    { "DirectDamageDealt",       (float)stats.DirectDamageDealt },
                    { "EffectivePoisonDamage",   (float)stats.EffectivePoisonDamage },
                    { "EffectiveDoomDamage",     (float)stats.EffectiveDoomDamage },
                    { "SupportDamageDealt",      (float)stats.SupportDamageDealt },
                    { "SelfBlock",               (float)stats.SelfBlock },
                    { "SupportBlock",            (float)stats.SupportBlock },
                    { "InterceptedDamage",       (float)stats.InterceptedDamage },
                    { "DamagePrevented",         (float)stats.DamagePrevented },
                    { "NominalEnergyProvided",   stats.NominalEnergyProvided },
                    { "EffectiveEnergyProvided", (float)stats.EffectiveEnergyProvided },
                    { "ClutchEnergyProvided",    stats.ClutchEnergyProvided },
                    { "TotalCardsDrawnForTeam",  (float)stats.TotalCardsDrawnForTeam },

                    // 额外元数据：显示名称与职业 ID（用于 UI 显示头像与名字）
                    { "DisplayName",             stats.DisplayName },
                    { "ClassId",                 stats.ClassId },

                    // 把当前三条能量条的阈值与庇护权重一并推给 UI，方便懒加载与 Tooltip 展示
                    { "OffenseThreshold",        _offenseThreshold },
                    { "DefenseThreshold",        _defenseThreshold },
                    { "SupportThreshold",        _supportThreshold },
                    // DamagePrevented 固定 1.0x：挡 1 滴血 = 1 分
                    { "PreventedWeight",         1.0f },

                    // 为兼容旧版 GDScript，暂时保留 EffectiveBlock = SelfBlock + SupportBlock
                    { "EffectiveBlock",          (float)(stats.SelfBlock + stats.SupportBlock) },

                    // 影响力审计所需的全局信息
                    { "TeamRawTotal",            (float)_teamTotalRawValue },
                    { "PersonalTimeWeighted",    (float)weighted },
                    { "TeamTimeWeightedTotal",   (float)teamWeightedTotal },
                    { "TeamEfficiency",          (float)CurrentEfficiency },
                    { "TotalPlayers",            totalPlayers },
                    { "DeadPlayers",             deadPlayers },
                    { "EnvWeight",               (float)_envWeight },
                    { "CurrentTurn",             _currentTurnIndex },
                    { "StandardUnit",            GetStandardUnit() }
                };
                if (includeRunRting)
                {
                    dict["RunRting"] = runRting;
                    dict["CombatRtingHistory"] = last3CombatRtings; // 最近三场战斗 rting（新→旧），用于总局 rting 悬停 tooltip
                    GD.Print($"[DPS-Debug][C#] 已将 RunRting={runRting:F4} 写入 dict 并推送给 Godot");
                }
                else
                    GD.Print("[DPS-Debug][C#] 本帧未推送 RunRting（includeRunRting=false，仅回合结束才推送）");

                // 探针：推送给 UI 的最终总和与阈值（分母决定满管）；含防护条合计便于在 godot.log 查看肉盾抵挡量
                GD.Print($"[DPS-Sync] 推送给 {playerName} | 直伤: {stats.DirectDamageDealt} | 毒/灾: {stats.EffectivePoisonDamage}/{stats.EffectiveDoomDamage} | 抵挡: 自保={stats.SelfBlock} 保护队友={stats.SupportBlock} 拦截={stats.InterceptedDamage} 庇护减伤={stats.DamagePrevented} | 阈值: {_offenseThreshold}");

                // 4. 调用 Godot 端的 UpdatePlayerScore(p_name, data)
                uiManager.Call("UpdatePlayerScore", playerName, dict);
            }
            catch (Exception ex)
            {
                // 防止 UI 同步异常导致战斗软锁，只打印错误并继续游戏逻辑
                GD.PrintErr($"DPSLedger.NotifyGodotUI: failed to push data for '{playerName}'. Exception: {ex}");
            }
        }
    }

    /// <summary>
    /// 联机同步桥接：IsHost 与 SendToAll 由 Hook 在 RunManager.InitializeShared 时注入。
    /// </summary>
    public static class MultiplayerBridge
    {
        public static bool IsAvailable => IsHost != null && SendToAll != null;
        /// <summary>是否为主机（仅主机发送）。</summary>
        public static Func<bool>? IsHost { get; set; }
        /// <summary>向所有玩家发送 DPS 数据。json=本局数据 JSON，isFinal=true 表示战斗胜利同步。</summary>
        public static Action<string, bool>? SendToAll { get; set; }
    }
}