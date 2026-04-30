extends Control

@export var total_lap_label: Label
@export var offense_lap_label: Label
@export var protect_lap_label: Label
@export var support_lap_label: Label
@export var NameLabel: Label
@export var offense: ColorRect
@export var protect: ColorRect
@export var support: ColorRect
@export var offense_icon: TextureRect
@export var protect_icon: TextureRect
@export var support_icon: TextureRect

@export var offense_threshold: float = 100.0
@export var protect_threshold: float = 75.0
@export var support_threshold: float = 20.0

var _fill_tween: Tween
var _lap_tween: Tween
var _heroicTween: Tween

var _prev_offense_lap: int = 0
var _prev_protect_lap: int = 0
var _prev_support_lap: int = 0
var _prev_total_lap: int = 0
# 整局贡献值 rting（替代原 lap counter），用于显示与排序
var _run_rting: float = 1.0
var _prev_run_rting: float = 1.0

# ===== UI 本地化（跟随游戏语言）=====
var _loc_lang: String = ""
var _loc_table: Dictionary = {}

func _detect_lang() -> String:
	# 例：zh_CN / en / en_US
	var locale := TranslationServer.get_locale()
	if locale != null and str(locale).to_lower().begins_with("zh"):
		return "zhs"
	return "eng"

func _load_loc_table(lang: String) -> Dictionary:
	var path := "res://localization/%s.cfg" % lang
	if not FileAccess.file_exists(path):
		push_warning("[DPS][Loc] missing localization file: %s" % path)
		return {}
	var fa := FileAccess.open(path, FileAccess.READ)
	if fa == null:
		push_warning("[DPS][Loc] failed to open localization file: %s" % path)
		return {}
	var txt := fa.get_as_text()
	return _parse_cfg_table(txt)

func _parse_cfg_table(txt: String) -> Dictionary:
	var out: Dictionary = {}
	if txt == null or txt.length() == 0:
		return out
	var lines := txt.split("\n", false)
	for raw in lines:
		var line := str(raw).strip_edges()
		if line == "" or line.begins_with("#") or line.begins_with(";"):
			continue
		# 允许 [section]，但不强依赖
		if line.begins_with("[") and line.ends_with("]"):
			continue
		var eq := line.find("=")
		if eq < 0:
			continue
		var key := line.substr(0, eq).strip_edges()
		var val := line.substr(eq + 1).strip_edges()
		if key == "":
			continue
		# 行尾注释截断
		var h := val.find("#")
		var s := val.find(";")
		var cut := -1
		if h >= 0:
			cut = h
		if s >= 0:
			cut = cut if cut >= 0 and cut < s else s
		if cut >= 0:
			val = val.substr(0, cut).strip_edges()
		# 引号包裹
		if val.length() >= 2 and ((val.begins_with("\"") and val.ends_with("\"")) or (val.begins_with("'") and val.ends_with("'"))):
			val = val.substr(1, val.length() - 2)
		# \n 转义
		val = val.replace("\\n", "\n")
		out[key] = val
	return out

func _t(key: String, fallback: String) -> String:
	var lang := _detect_lang()
	if _loc_lang != lang or _loc_table.is_empty():
		_loc_lang = lang
		_loc_table = _load_loc_table(lang)
	if _loc_table.has(key):
		return str(_loc_table[key])
	return fallback

func get_run_rting() -> float:
	return _run_rting

func _get_offense_mat() -> ShaderMaterial:
	if offense == null:
		return null
	return offense.material as ShaderMaterial

func _get_protect_mat() -> ShaderMaterial:
	if protect == null:
		return null
	return protect.material as ShaderMaterial

func _get_support_mat() -> ShaderMaterial:
	if support == null:
		return null
	return support.material as ShaderMaterial

func _ready() -> void:
	print("--- 正在初始化卡片 ---")

	# 动态实例时自动抓取子节点
	offense = find_child("offense") as ColorRect
	print("【DEBUG】offense 节点找到没？ ", offense)

	if offense != null:
		print("【DEBUG】offense 的材质是什么？ ", offense.material)
		if offense.material == null:
			print("【致命错误】Shader 材质丢失！请去 Godot 编辑器里挂载！")

	protect = find_child("protect") as ColorRect
	support = find_child("support") as ColorRect
	if offense_icon == null:
		offense_icon = find_child("offense_icon", true, false) as TextureRect
	if protect_icon == null:
		protect_icon = find_child("protect_icon", true, false) as TextureRect
	if support_icon == null:
		support_icon = find_child("support_icon", true, false) as TextureRect

	# 若编辑器未手动绑定 NameLabel，则在运行时自动抓取名为 "Name" 的 Label
	if NameLabel == null:
		var name_node = find_child("Name", true, false)
		if name_node is Label:
			NameLabel = name_node

	# Label 颜色全部设为白色，防止默认颜色导致“隐身”
	if total_lap_label != null:
		total_lap_label.modulate = Color.WHITE
	if offense_lap_label != null:
		offense_lap_label.modulate = Color.WHITE
	if protect_lap_label != null:
		protect_lap_label.modulate = Color.WHITE
	if support_lap_label != null:
		support_lap_label.modulate = Color.WHITE

	# 初始化材质 fill 为 0（后续 UpdateUI 会接管）
	SetFillImmediate(_get_offense_mat(), 0.0)
	SetFillImmediate(_get_protect_mat(), 0.0)
	SetFillImmediate(_get_support_mat(), 0.0)

	# 解决悬浮窗不弹出的终极补丁：
	# 根节点忽略鼠标，防止挡住游戏；关键控件则拦截鼠标以便触发 Tooltip
	self.mouse_filter = Control.MOUSE_FILTER_IGNORE
	if NameLabel != null:
		NameLabel.mouse_filter = Control.MOUSE_FILTER_STOP
	if total_lap_label != null:
		total_lap_label.mouse_filter = Control.MOUSE_FILTER_STOP
	if offense != null:
		offense.mouse_filter = Control.MOUSE_FILTER_STOP
	if protect != null:
		protect.mouse_filter = Control.MOUSE_FILTER_STOP
	if support != null:
		support.mouse_filter = Control.MOUSE_FILTER_STOP


func UpdateUI(data) -> void:
	if data == null:
		print("[DPS-Debug][Card] UpdateUI 跳过：data 为 null")
		return

	# Debug：本帧是否带 RunRting / 动态阈值 / 当局贡献数据（用于排查“名字颜色/排序/总局 rting 不更新”）
	print("[DPS-Debug][Card] UpdateUI 数据键 has(RunRting)=%s has(OffenseThreshold)=%s has(PersonalTimeWeighted)=%s has(EnvWeight)=%s" % [
		data.has("RunRting"), data.has("OffenseThreshold"), data.has("PersonalTimeWeighted"), data.has("EnvWeight")
	])

	# 使用后端推送的动态阈值（进攻/防守/资源条满管刻度），无则用本地默认
	if data.has("OffenseThreshold"):
		offense_threshold = float(data["OffenseThreshold"])
	if data.has("DefenseThreshold"):
		protect_threshold = float(data["DefenseThreshold"])
	if data.has("SupportThreshold"):
		support_threshold = float(data["SupportThreshold"])

	# ===== 1. offense =====
	var offense_red: float = float(data["DirectDamageDealt"])
	var offense_purple: float = float(data["EffectivePoisonDamage"] + data["EffectiveDoomDamage"])
	var offense_gold: float = float(data["SupportDamageDealt"])
	# 与后端一致：直伤 1.0 + 异常 1.0 + 辅助增伤 1.0
	var offense_total: float = offense_red + offense_purple + offense_gold * 1.0

	var offense_lap: int
	var offense_fill: float
	var offense_result := ComputeLapAndFill(offense_total, offense_threshold)
	offense_lap = offense_result[0]
	offense_fill = offense_result[1]

	var offense_ratios: Vector3 = Vector3.ZERO
	if offense_total > 0.0:
		offense_ratios = Vector3(offense_red, offense_purple, offense_gold)

	# ===== 2. protect =====
	# 细分：自保格挡 / 保护队友 / 拦截挡刀 / 庇护减伤
	var self_block: float = float(data.get("SelfBlock", 0.0))
	var support_block: float = float(data.get("SupportBlock", 0.0))
	var intercept_block: float = float(data.get("InterceptedDamage", 0.0))
	var protect_prevent: float = float(data.get("DamagePrevented", 0.0))
	var prevented_weight: float = float(data.get("PreventedWeight", 1.0))
	# 能量条分数：自保 1.0，保护队友 1.5，拦截 2.0，庇护减伤 1.0
	var protect_total: float = (
		self_block * 1.0
		+ support_block * 1.5
		+ intercept_block * 2.0
		+ protect_prevent * prevented_weight
	)

	var protect_lap: int
	var protect_fill: float
	var protect_result := ComputeLapAndFill(protect_total, protect_threshold)
	protect_lap = protect_result[0]
	protect_fill = protect_result[1]

	var protect_ratios: Vector2 = Vector2.ZERO
	if protect_total > 0.0:
		# Shader 仍然是两段配色：左侧统一显示所有格挡贡献，自保/保护/拦截混在一起；
		# 右侧显示庇护减伤部分。
		var block_mix: float = self_block + support_block + intercept_block
		protect_ratios = Vector2(block_mix, protect_prevent)

	# ===== 3. support =====
	var nominal_energy: float = float(data.get("NominalEnergyProvided", 0.0))
	var effective_energy: float = float(data.get("EffectiveEnergyProvided", 0.0))
	var clutch_energy: float = float(data.get("ClutchEnergyProvided", 0.0))
	var team_efficiency: float = float(data.get("TeamEfficiency", 0.0))
	var energy_base: float = nominal_energy + effective_energy + clutch_energy
	var support_energy_score: float = energy_base * team_efficiency
	var support_draw_score: float = float(data.get("TotalCardsDrawnForTeam", 0.0))
	var support_total: float = support_energy_score + support_draw_score

	var support_lap: int
	var support_fill: float
	var support_result := ComputeLapAndFill(support_total, support_threshold)
	support_lap = support_result[0]
	support_fill = support_result[1]

	var support_ratios: Vector2 = Vector2.ZERO
	if support_total > 0.0:
		support_ratios = Vector2(float(support_energy_score), float(support_draw_score))

	# ===== 3. 影响力评分：BaseContribution + 环境/逆境/Act 权重 =====
	var impact := CalculateFinalScore(data, offense_total, protect_total, support_total)
	# 使用“动态效率锚定”：个人本场加权贡献 / StandardUnit（非零和，及格线=1.0）
	var standard_unit: float = float(data.get("StandardUnit", 100.0))
	if standard_unit <= 0.0:
		standard_unit = 100.0
	var personal_weighted: float = float(data.get("PersonalTimeWeighted", offense_total + protect_total + support_total))
	var base_contribution: float = personal_weighted / standard_unit
	var w_env: float = float(impact.get("env", 1.0))
	var w_pressure: float = float(impact.get("pressure", 1.0))
	# 时长权重只用于说明：PersonalTimeWeighted 已经包含了回合加权
	var w_intensity: float = float(impact.get("intensity", 1.0))
	var w_act: float = float(data.get("W_act", 1.0))
	var final_score: float = base_contribution * w_env * w_pressure * w_act

	# ===== 4. 能量条后显示圈数(★×N) + 本局总分 + 图标（进攻/防守/资源）=====
	if offense_lap_label != null:
		var offense_star := ""
		if offense_lap == 1:
			offense_star = "★"
		elif offense_lap > 1:
			offense_star = "★×%d" % offense_lap
		# A: 显示为 ★×N (total)
		if offense_star != "":
			offense_lap_label.text = "%s (%.0f)" % [offense_star, offense_total]
		else:
			offense_lap_label.text = "%.0f" % offense_total
	if offense_icon != null:
		offense_icon.visible = true

	if protect_lap_label != null:
		var protect_star := ""
		if protect_lap == 1:
			protect_star = "★"
		elif protect_lap > 1:
			protect_star = "★×%d" % protect_lap
		if protect_star != "":
			protect_lap_label.text = "%s (%.0f)" % [protect_star, protect_total]
		else:
			protect_lap_label.text = "%.0f" % protect_total
	if protect_icon != null:
		protect_icon.visible = true

	if support_lap_label != null:
		var support_star := ""
		if support_lap == 1:
			support_star = "★"
		elif support_lap > 1:
			support_star = "★×%d" % support_lap
		if support_star != "":
			support_lap_label.text = "%s (%.0f)" % [support_star, support_total]
		else:
			support_lap_label.text = "%.0f" % support_total
	if support_icon != null:
		support_icon.visible = true

	# ----- rting：整局贡献值，仅当后端在回合结束时推送 RunRting 时刷新 -----
	var rting: float = _run_rting
	var rting_updated: bool = data.has("RunRting")
	if rting_updated:
		rting = float(data["RunRting"])
		_run_rting = rting
		print("[DPS-Rting][Card] 回合结束刷新 rting=%.4f _prev=%.4f" % [rting, _prev_run_rting])
		if total_lap_label != null:
			total_lap_label.text = "%.2f" % rting
			# 总局 rting 悬停：显示过去三场战斗的 rting（上一场、上上次、上上上次）
			if data.has("CombatRtingHistory") and data["CombatRtingHistory"] is Array:
				var hist: Array = data["CombatRtingHistory"]
				var tt := _t("ui.runrting.tooltip.header", "总局 rting: %.2f（各场 rting 之和 ÷ 战斗房间数）\n") % rting
				if hist.size() >= 1:
					tt += (_t("ui.runrting.tooltip.last1", "上一场: %.2f\n") % hist[0])
				if hist.size() >= 2:
					tt += (_t("ui.runrting.tooltip.last2", "上上次: %.2f\n") % hist[1])
				if hist.size() >= 3:
					tt += (_t("ui.runrting.tooltip.last3", "上上上次: %.2f") % hist[2])
				total_lap_label.tooltip_text = tt
			else:
				total_lap_label.tooltip_text = (_t("ui.runrting.tooltip.header_single", "总局 rting: %.2f（各场 rting 之和 ÷ 战斗房间数）") % rting)
			# 总局 rting 颜色：<1.0 偏红橙，>1.0 偏纯绿
			if rting < 1.0:
				var t_down: float = clampf((1.0 - rting) / 1.0, 0.0, 1.0)
				# 从橙色 (#FFA500) 向红色 (#FF3333) 过渡
				var r := 1.0
				var g := lerpf(0.65, 0.2, t_down)
				var b := lerpf(0.0, 0.2, t_down)
				total_lap_label.modulate = Color(r, g, b, 1.0)
			else:
				var t_up: float = clampf((rting - 1.0) / 1.0, 0.0, 1.0)
				# 从中性白到纯绿 (#00FF00)
				var r2 := lerpf(1.0, 0.0, t_up)
				var g2 := 1.0
				var b2 := lerpf(1.0, 0.0, t_up)
				total_lap_label.modulate = Color(r2, g2, b2, 1.0)
		else:
			print("[DPS-Rting][Card] 警告: total_lap_label 为 null，无法显示 rting")

	var total_lap: int = offense_lap + protect_lap + support_lap

	# ===== 4. 名字颜色与 HEROIC 状态（仅与当局 rting 即 base_contribution 有关，与全局 rting 无关）=====
	if NameLabel != null:
		var current_rting: float = base_contribution

		# 极致红绿梯度：越低越红，越高越绿
		if current_rting < 0.6:
			# 警戒红，透明度 0.8
			NameLabel.modulate = Color(1.0, 0.2, 0.2, 0.8) # #FF3333
		elif current_rting < 1.0:
			# 警告橙
			NameLabel.modulate = Color(1.0, 0.65, 0.0, 1.0) # #FFA500
		elif current_rting < 1.8:
			# 黄绿色：合格/良好
			NameLabel.modulate = Color(0.68, 1.0, 0.18, 1.0) # #ADFF2F
		elif current_rting < 2.8:
			# 鲜艳绿：在名字两侧加 [ ]
			NameLabel.modulate = Color(0.2, 0.8, 0.2, 1.0) # #32CD32
			if not NameLabel.text.begins_with("["):
				NameLabel.text = "[" + NameLabel.text + "]"
		else:
			# 极限荧光绿
			NameLabel.modulate = Color(0.0, 1.0, 0.0, 1.0) # #00FF00
			if not NameLabel.text.begins_with("["):
				NameLabel.text = "[" + NameLabel.text + "]"

		# 极限档位：> 2.8 时添加名字缩放脉冲 Tween，否则恢复为 1.0
		if current_rting > 2.8:
			if _heroicTween:
				_heroicTween.kill()
			_heroicTween = create_tween()
			_heroicTween.set_loops()
			_heroicTween.tween_property(
				NameLabel,
				"scale",
				Vector2(1.1, 1.1),
				0.4
			).set_ease(Tween.EASE_IN_OUT).set_trans(Tween.TRANS_SINE)
			_heroicTween.tween_property(
				NameLabel,
				"scale",
				Vector2.ONE,
				0.4
			).set_ease(Tween.EASE_IN_OUT).set_trans(Tween.TRANS_SINE)
		else:
			if _heroicTween:
				_heroicTween.kill()
				_heroicTween = null
			NameLabel.scale = Vector2.ONE

		# 纯文字 Tooltip（名字颜色仅看当局 rting = base_contribution）
		var tt := ""
		tt += _t("ui.name.tooltip.title", "战力评级机制\n")
		tt += (_t("ui.name.tooltip.efficiency", "个人效率: %.2f (含当前回合加权: %.1fx)\n") % [base_contribution, w_intensity])
		tt += (_t("ui.name.tooltip.mult", "倍率乘区: Act加成(%.1f) × 逆境(%.1f) × 环境(%.2f)\n") % [w_act, w_pressure, w_env])
		tt += (_t("ui.name.tooltip.final", "综合评分: %.2f\n") % final_score)
		tt += (_t("ui.name.tooltip.standard", "当前房间合格线: %.0f") % standard_unit)
		NameLabel.tooltip_text = tt

	# ===== 5. Tooltip 明细 =====
	# 攻击条：显示贡献组成与权重
	if offense != null:
		var offense_tooltip := ""
		offense_tooltip += (_t("ui.offense.direct_short", "直伤: %.0f (x1.0)\n") % offense_red)
		offense_tooltip += (_t("ui.offense.status_short", "异常: %.0f (x1.0)\n") % offense_purple)
		offense_tooltip += (_t("ui.offense.support_short", "辅伤: %.0f (x1.2)") % offense_gold)
		offense.tooltip_text = offense_tooltip

	# 防护条：分解为自保 / 保护 / 拦截 / 庇护
	if protect != null:
		var protect_tooltip := ""
		protect_tooltip += (_t("ui.protect.self_block_short", "自保格挡: %.0f (x1.0)\n") % self_block)
		protect_tooltip += (_t("ui.protect.ally_block_short", "保护队友: %.0f (x2.0)\n") % support_block)
		protect_tooltip += (_t("ui.protect.intercept_short", "拦截挡刀: %.0f (x2.0)\n") % intercept_block)
		protect_tooltip += (_t("ui.protect.prevented_short", "庇护减伤: %.0f (x%.1f)") % [protect_prevent, prevented_weight])
		protect.tooltip_text = protect_tooltip

	# 辅助条：与防护条同格式 —— 名称: 数值 (x权重)
	if support != null:
		var support_tooltip := ""
		var unit_eff := team_efficiency
		var clutch_mult := 1.5
		support_tooltip += (_t("ui.support.nominal_energy", "普通能量: %.0f × %.2f\n") % [nominal_energy, unit_eff])
		support_tooltip += (_t("ui.support.effective_energy", "有效能量: %.0f × %.2f ×2\n") % [effective_energy, unit_eff])
		support_tooltip += (_t("ui.support.clutch_energy", "救急能量: %.0f × %.2f ×3\n") % [clutch_energy, unit_eff])
		support_tooltip += _t("ui.support.divider", "\n")
		support_tooltip += (_t("ui.support.synergy_draw", "策应抽牌: %.0f (每张=1分)\n") % support_draw_score)
		support_tooltip += (_t("ui.support.total", "资源总分: 能量分 %.0f + 策应 %.0f = %.0f") % [support_energy_score, support_draw_score, support_total])
		support.tooltip_text = support_tooltip

	# ===== 5. fill_amount Tween =====
	if _fill_tween:
		_fill_tween.kill()
	_fill_tween = create_tween()
	_fill_tween.set_parallel(true)

	var offense_mat := _get_offense_mat()
	if offense_mat != null:
		(offense_mat as ShaderMaterial).set_shader_parameter("ratios", offense_ratios)
		AnimateFill(offense_mat, offense_fill)

	var protect_mat := _get_protect_mat()
	if protect_mat != null:
		(protect_mat as ShaderMaterial).set_shader_parameter("ratios", protect_ratios)
		AnimateFill(protect_mat, protect_fill)

	var support_mat := _get_support_mat()
	if support_mat != null:
		(support_mat as ShaderMaterial).set_shader_parameter("ratios", support_ratios)
		AnimateFill(support_mat, support_fill)

	# ===== 6. rting 仅在回合结束刷新时，若上升则触发弹性缩放 =====
	if rting_updated:
		var rting_increased: bool = rting > _prev_run_rting
		if rting_increased and total_lap_label != null:
			PlayLapBounce(total_lap_label)
			print("[DPS-Rting][Card] rting 上升 触发 Bounce: %.4f -> %.4f" % [_prev_run_rting, rting])
		_prev_run_rting = rting

	# 能量条圈数发生提升时，对应 label 做一次弹跳动画
	if offense_lap_label != null and offense_lap > _prev_offense_lap:
		PlayLapBounce(offense_lap_label)
	if protect_lap_label != null and protect_lap > _prev_protect_lap:
		PlayLapBounce(protect_lap_label)
	if support_lap_label != null and support_lap > _prev_support_lap:
		PlayLapBounce(support_lap_label)

	_prev_offense_lap = offense_lap
	_prev_protect_lap = protect_lap
	_prev_support_lap = support_lap
	_prev_total_lap = total_lap


func ComputeLapAndFill(total: float, threshold: float) -> Array:
	if threshold <= 0.0 or total <= 0.0:
		return [0, 0.0]

	var lap: int = int(total / threshold)
	var remainder: float = total - float(lap) * threshold
	var fill: float = clamp(remainder / threshold, 0.0, 1.0)
	return [lap, fill]


func SetFillImmediate(mat: ShaderMaterial, value: float) -> void:
	if mat == null:
		return
	(mat as ShaderMaterial).set_shader_parameter("fill_amount", clamp(value, 0.0, 1.0))


func AnimateFill(mat: ShaderMaterial, target_fill: float) -> void:
	if mat == null:
		return

	target_fill = clamp(target_fill, 0.0, 1.0)

	_fill_tween.tween_property(
		mat,
		"shader_parameter/fill_amount",
		target_fill,
		0.3
	).set_ease(Tween.EASE_OUT).set_trans(Tween.TRANS_CUBIC)


func PlayLapBounce(target_label: Label) -> void:
	if target_label == null:
		return

	if _lap_tween:
		_lap_tween.kill()

	target_label.scale = Vector2(1.5, 1.5)

	_lap_tween = create_tween()
	_lap_tween.tween_property(
		target_label,
		"scale",
		Vector2.ONE,
		0.4
	).set_ease(Tween.EASE_OUT).set_trans(Tween.TRANS_ELASTIC)


# 计算玩家最终影响力评分（BaseContribution + 环境/压力/时长权重）
func CalculateFinalScore(data, offense_total: float, protect_total: float, support_total: float) -> Dictionary:
	var result := {
		"env": 1.0,
		"pressure": 1.0,
		"intensity": 1.0
	}

	# 使用后端按时长系数加权后的总贡献，而不是简单的三条能量条之和
	var personal_raw: float = float(data.get("PersonalTimeWeighted", offense_total + protect_total + support_total))
	if personal_raw <= 0.0:
		print("[DPS-Debug][Card] CalculateFinalScore 提前返回：personal_raw<=0 (=%s)" % personal_raw)
		return result

	var team_raw: float = float(data.get("TeamTimeWeightedTotal", personal_raw))
	var total_players: int = int(data.get("TotalPlayers", 1))
	var dead_players: int = int(data.get("DeadPlayers", 0))
	var turn_index: int = int(data.get("CurrentTurn", 1))
	var w_env: float = float(data.get("EnvWeight", 1.0))

	if team_raw <= 0.0 or total_players <= 0:
		print("[DPS-Debug][Card] CalculateFinalScore 提前返回：team_raw=%s total_players=%s" % [team_raw, total_players])
		return result

	# 旧版 BaseContribution（占比 × 人数）仅用于兼容日志，不再回传到 UI
	var base_contrib: float = (personal_raw / team_raw) * float(total_players)

	# W_pressure：1.0 + 0.5 * (死亡人数 / (总人数 - 1))，上限 1.5
	var denom: int = max(total_players - 1, 1)
	dead_players = clamp(dead_players, 0, max(total_players - 1, 0))
	var death_ratio: float = 0.0
	if denom > 0:
		death_ratio = float(dead_players) / float(denom)
	var w_pressure: float = 1.0 + min(0.5 * death_ratio, 0.5)

	# W_intensity：仅用作 Tooltip 展示（实际加权在后端：第8回合起成长，第14回合到1.1）
	var w_intensity: float = 1.0
	if turn_index >= 8 and turn_index < 14:
		var t := float(turn_index - 8) / 6.0
		w_intensity = 1.0 + 0.1 * t
	elif turn_index >= 14:
		w_intensity = 1.1

	result["env"] = w_env
	result["pressure"] = w_pressure
	result["intensity"] = w_intensity
	result["total_players"] = total_players
	result["dead_players"] = dead_players

	print("[DPS-Debug][Card] CalculateFinalScore base=%.3f env=%.2f pressure=%.2f intensity=%.2f" % [base_contrib, w_env, w_pressure, w_intensity])
	return result
