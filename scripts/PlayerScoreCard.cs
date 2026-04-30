using Godot;
using MegaCrit.Sts2.Mods.DPS;

public partial class PlayerScoreCard : Control
{
    [Export] public Label LapCounter;
    [Export] public ColorRect offense;
    [Export] public ColorRect protect;
    [Export] public ColorRect support;

    [Export] public float offenseThreshold = 100f;
    [Export] public float protectThreshold = 75.0f;
    [Export] public float supportThreshold = 20.0f;
    
    private Tween _offenseTween;
    private Tween _protectTween;
    private Tween _supportTween;
    private Tween _lapTween;

    private int _prevOffenseLap = 0;
    private int _prevProtectLap = 0;

    private ShaderMaterial OffenseMat => offense?.Material as ShaderMaterial;
    private ShaderMaterial ProtectMat => protect?.Material as ShaderMaterial;
    private ShaderMaterial SupportMat => support?.Material as ShaderMaterial;

    public override void _Ready()
    {
        SetFillImmediate(OffenseMat, 0f);
        SetFillImmediate(ProtectMat, 0f);
        SetFillImmediate(SupportMat, 0f);
        LapCounter.Text = string.Empty;
        LapCounter.Scale = Vector2.One;
    }

    public void UpdateUI(PlayerStatsData data)
    {
        if (data == null) return;

        // ===== 1. offense =====
        float offenseRed = (float)data.DirectDamageDealt;
        float offensePurple = data.EffectivePoisonDamage + data.EffectiveDoomDamage;
        float offenseGold = (float)data.SupportDamageDealt;
        // 与后端一致的输出评分: 直伤1.0 + 异常1.0 + 辅助增伤1.2
        float offenseTotal = (float)(
            data.DirectDamageDealt
            + data.EffectivePoisonDamage
            + data.EffectiveDoomDamage
            + data.SupportDamageDealt * 1.2m);

        (int offenseLap, float offenseFill) = ComputeLapAndFill(offenseTotal, offenseThreshold);
        Vector3 offenseRatios = offenseTotal > 0f
            ? new Vector3(offenseRed, offensePurple, offenseGold)
            : Vector3.Zero;

        // ===== 2. protect =====
        float selfBlock = (float)data.SelfBlock;
        float supportBlock = (float)data.SupportBlock;
        float interceptedDmg = (float)data.InterceptedDamage;
        float protectPrevent = (float)data.DamagePrevented;
        // 自保格挡 1.0，拦截挡刀 2.5，庇护减伤 1.0（用于 UI 能量条）
        float preventedWeight = 1.0f;
        float protectTotal = selfBlock * 1.0f
                             + supportBlock * 2.0f
                             + interceptedDmg * 2.5f
                             + protectPrevent * preventedWeight;

        (int protectLap, float protectFill) = ComputeLapAndFill(protectTotal, protectThreshold);
        Vector2 protectRatios = protectTotal > 0f
            ? new Vector2(selfBlock + supportBlock, protectPrevent)
            : Vector2.Zero;

        // ===== 3. support =====
        int energyRaw = data.EffectiveEnergyProvided;
        int supportEnergyScore = energyRaw * 15;
        int supportDrawScore = data.TotalCardsDrawnForTeam;
        float supportTotal = supportEnergyScore + supportDrawScore;

        (int supportLap, float supportFill) = ComputeLapAndFill(supportTotal, supportThreshold);
        Vector2 supportRatios = supportTotal > 0f
            ? new Vector2(supportEnergyScore, supportDrawScore)
            : Vector2.Zero;

        // ===== 4. Lap 文本 =====
        LapCounter.Text = BuildLapText(offenseLap, protectLap);

        // ===== 6. Tooltip 明细 =====
        if (offense != null)
        {
            offense.TooltipText =
                $"{DpsLoc.T("ui.section.offense", "【输出明细】")}\n" +
                $"{DpsLoc.T("ui.offense.direct", "直接伤害")}: {offenseRed:F0} (x1.0)\n" +
                $"{DpsLoc.T("ui.offense.status", "异常伤害")}: {offensePurple:F0} (x1.0)\n" +
                $"{DpsLoc.T("ui.offense.support", "辅助增伤")}: {offenseGold:F0} (x1.2)";
        }

        if (protect != null)
        {
            protect.TooltipText =
                $"{DpsLoc.T("ui.section.protect", "【防护明细】")}\n" +
                $"{DpsLoc.T("ui.protect.self_block", "自保格挡")}: {selfBlock:F0} (x1.0)\n" +
                $"{DpsLoc.T("ui.protect.ally_block", "保护队友")}: {supportBlock:F0} (x2.0)\n" +
                $"{DpsLoc.T("ui.protect.intercept", "拦截挡刀")}: {interceptedDmg:F0} (x2.5)\n" +
                $"{DpsLoc.T("ui.protect.prevented", "庇护减伤")}: {protectPrevent:F0} (x{preventedWeight:F2})";
        }

        if (support != null)
        {
            support.TooltipText =
                $"{DpsLoc.T("ui.section.support", "【辅助明细】")}\n" +
                $"{DpsLoc.T("ui.support.energy", "提供能量")}: {energyRaw} (x15.0)\n" +
                $"{DpsLoc.T("ui.support.draw", "提供抽牌")}: {supportDrawScore} (x8.0)";
        }

        if (OffenseMat != null)
        {
            OffenseMat.SetShaderParameter("ratios", offenseRatios);
            AnimateBar(offense, ref _offenseTween, offenseFill);
        }

        if (ProtectMat != null)
        {
            ProtectMat.SetShaderParameter("ratios", protectRatios);
            AnimateBar(protect, ref _protectTween, protectFill);
        }

        if (SupportMat != null)
        {
            SupportMat.SetShaderParameter("ratios", supportRatios);
            AnimateBar(support, ref _supportTween, supportFill);
        }

        // ===== 6. Lap 增加时触发弹性缩放动画 =====
        bool offenseIncreased = offenseLap > _prevOffenseLap;
        bool protectIncreased = protectLap > _prevProtectLap;

        if (offenseIncreased || protectIncreased)
        {
            PlayLapBounce();
        }

        _prevOffenseLap = offenseLap;
        _prevProtectLap = protectLap;
    }

    private (int lap, float fill) ComputeLapAndFill(float total, float threshold)
    {
        if (threshold <= 0f || total <= 0f)
            return (0, 0f);

        int lap = (int)(total / threshold);
        float remainder = total - lap * threshold;
        float fill = Mathf.Clamp(remainder / threshold, 0f, 1f);
        return (lap, fill);
    }

    private string BuildLapText(int offenseLap, int protectLap)
    {
        string text = string.Empty;

        if (offenseLap > 0)
            text += $"⚔️x{offenseLap}";

        if (protectLap > 0)
        {
            if (!string.IsNullOrEmpty(text))
                text += " ";
            text += $"🛡️x{protectLap}";
        }

        return text;
    }

    private void SetFillImmediate(ShaderMaterial mat, float value)
    {
        if (mat == null) return;
        mat.SetShaderParameter("fill_amount", Mathf.Clamp(value, 0f, 1f));
    }

    // 通用：为某条进度条的 Shader fill_amount 做 0.5 秒平滑动画
    private void AnimateBar(ColorRect bar, ref Tween activeTween, float targetValue)
    {
        if (bar == null) return;
        var mat = bar.Material as ShaderMaterial;
        if (mat == null) return;

        // 先终止旧的 Tween，避免并发冲突
        activeTween?.Kill();

        targetValue = Mathf.Clamp(targetValue, 0f, 1f);

        // 针对当前条创建新的 Tween，使用圆形缓动 + EaseOut，获得减速打击感
        activeTween = bar.CreateTween();
        activeTween.TweenProperty(
                mat,
                "shader_parameter/fill_amount",
                targetValue,
                0.5f
            )
            .SetEase(Tween.EaseType.Out)
            .SetTrans(Tween.TransitionType.Circ);
    }

    // lap 变多时，对 LapCounter 做 1.5 -> 1.0 的弹性缩放
    private void PlayLapBounce()
    {
        if (LapCounter == null) return;

        _lapTween?.Kill();
        LapCounter.Scale = new Vector2(1.5f, 1.5f);

        _lapTween = CreateTween();
        _lapTween.TweenProperty(
                LapCounter,
                "scale",
                Vector2.One,
                0.4f
            )
            .SetEase(Tween.EaseType.Out)
            .SetTrans(Tween.TransitionType.Elastic);
    }
}