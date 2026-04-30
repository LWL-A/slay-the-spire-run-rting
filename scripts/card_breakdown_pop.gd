extends Panel

# ====== 表头引用（可用 Button 或 Label） ======
@export var ColCardName: Control
@export var ColCount: Control
@export var ColEnergy: Control
@export var ColScore: Control
@export var ColDebuff1: Control
@export var ColDebuff2: Control
@export var ColExtra: Control

# ====== 行容器（滚动区域里的 VBox） ======
@export var RowVBox: VBoxContainer

# 当前行数据：数组，每个元素是一个 Dictionary
# 约定字段：
# offense 模式: { card_name, count, energy, score, debuff_main, debuff_other, extra }
# protect 模式: 同上，只是字段含义不同
# support 模式: extra 里可以放 “名义/有效/救急/策应/有效策应” 拼好的字符串
var _rows: Array = []

# 当前排序状态
var _sort_key: String = "score"
var _sort_asc: bool = false

# 当前模式: "offense" / "protect" / "support"（只是给你自己判断用，可选）
var _mode: String = "offense"
var _header_key_map: Dictionary = {}

# ====== 简易本地化表（与 RunRting 保持一致：zhs/eng.cfg） ======
var _loc_lang: String = ""
var _loc_table: Dictionary = {}


func _ready() -> void:
	# 默认隐藏，外面点到能量条再 show()
	visible = false

	# 预先加载一次本地化（避免第一次 set_data 时卡顿）
	_detect_lang()

	_header_key_map = {
		ColCardName: "card_name",
		ColCount: "count",
		ColEnergy: "energy",
		ColScore: "score",
		ColDebuff1: "debuff_main",
		ColDebuff2: "debuff_other",
		ColExtra: "extra",
	}

	# 表头排序：Button 用 pressed；Label/其他 Control 用 gui_input
	for header in _header_key_map.keys():
		if header == null:
			continue
		header.mouse_filter = Control.MOUSE_FILTER_STOP
		var key: String = _header_key_map[header]
		if header is BaseButton:
			var btn := header as BaseButton
			if not btn.pressed.is_connected(_on_header_pressed.bind(key)):
				btn.pressed.connect(_on_header_pressed.bind(key))
		else:
			if not header.gui_input.is_connected(_on_header_gui_input.bind(key)):
				header.gui_input.connect(_on_header_gui_input.bind(key))

func _gui_input(event: InputEvent) -> void:
	# 点击 Panel 外框不处理，真正的排序在表头 label 上通过 _on_header_gui_input
	pass


# ====== 对外接口：给 C# 或上层 GDScript 调用 ======

# mode: "offense" / "protect" / "support"
# rows: 数组，每个元素形如:
# { "card_name": "Strike",
#   "count": 6,
#   "energy": 6,
#   "score": 36,
#   "debuff_main": "易伤+4",
#   "debuff_other": "中毒+6",
#   "extra": "+12 额外伤害" }
func set_data(mode: String, rows: Array) -> void:
	_mode = mode
	_rows = rows.duplicate(true)
	_apply_headers_by_mode(mode)
	# 默认按 score 从高到低
	_sort_key = "score"
	_sort_asc = false
	_sort_and_rebuild()


# ====== 排序与重建 UI ======

func _sort_and_rebuild() -> void:
	if _rows.is_empty():
		_clear_rows()
		return

	_rows.sort_custom(self, "_compare_rows")
	_rebuild_rows()


func _compare_rows(a: Dictionary, b: Dictionary) -> bool:
	var va = _to_sort_value(a.get(_sort_key, 0))
	var vb = _to_sort_value(b.get(_sort_key, 0))
	return va < vb if _sort_asc else va > vb


func _to_sort_value(v):
	match typeof(v):
		TYPE_INT, TYPE_FLOAT:
			return float(v)
		TYPE_STRING:
			var s := str(v).strip_edges()
			# 尝试从字符串里抽取首个数字（例如 "易伤+4", "+12 额外伤害", "1.2/0.8/0.0"）
			var re := RegEx.new()
			if re.compile("[-+]?\\d+(?:\\.\\d+)?") == OK:
				var m := re.search(s)
				if m != null:
					return float(m.get_string())
			return s
		_:
			return str(v)


func _clear_rows() -> void:
	if RowVBox == null:
		return
	for child in RowVBox.get_children():
		child.queue_free()


func _rebuild_rows() -> void:
	_clear_rows()
	if RowVBox == null:
		return

	for row in _rows:
		var h := HBoxContainer.new()
		h.size_flags_horizontal = Control.SIZE_EXPAND_FILL
		h.custom_minimum_size.y = 18

		var lbl_card := _make_cell(row.get("card_name", ""))
		var lbl_count := _make_cell(str(row.get("count", 0)))
		var lbl_energy := _make_cell(str(row.get("energy", 0)))
		var lbl_score := _make_cell(str(row.get("score", 0)))
		var lbl_debuff1 := _make_cell(str(row.get("debuff_main", "")))
		var lbl_debuff2 := _make_cell(str(row.get("debuff_other", "")))
		var lbl_extra := _make_cell(str(row.get("extra", "")))

		h.add_child(lbl_card)
		h.add_child(lbl_count)
		h.add_child(lbl_energy)
		h.add_child(lbl_score)
		h.add_child(lbl_debuff1)
		h.add_child(lbl_debuff2)
		h.add_child(lbl_extra)

		RowVBox.add_child(h)


func _make_cell(text: String) -> Label:
	var lbl := Label.new()
	lbl.text = text
	lbl.autowrap_mode = TextServer.AUTOWRAP_OFF
	lbl.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	lbl.horizontal_alignment = HORIZONTAL_ALIGNMENT_LEFT
	lbl.mouse_filter = Control.MOUSE_FILTER_PASS
	return lbl


func _set_header_text(node: Control, text: String) -> void:
	if node == null:
		return
	if node is Label:
		(node as Label).text = text
	elif node is BaseButton:
		(node as BaseButton).text = text


func _apply_headers_by_mode(mode: String) -> void:
	match mode:
		"offense":
			_set_header_text(ColCardName, _t("ui.cardbreak.offense.card", "卡名"))
			_set_header_text(ColCount, _t("ui.cardbreak.offense.count", "次数"))
			_set_header_text(ColEnergy, _t("ui.cardbreak.offense.energy", "能量耗费"))
			_set_header_text(ColScore, _t("ui.cardbreak.offense.score", "加分"))
			_set_header_text(ColDebuff1, _t("ui.cardbreak.offense.debuff_main", "易伤"))
			_set_header_text(ColDebuff2, _t("ui.cardbreak.offense.debuff_other", "其他debuff"))
			_set_header_text(ColExtra, _t("ui.cardbreak.offense.extra", "额外伤害"))
		"protect":
			_set_header_text(ColCardName, _t("ui.cardbreak.protect.card", "卡名"))
			_set_header_text(ColCount, _t("ui.cardbreak.protect.count", "次数"))
			_set_header_text(ColEnergy, _t("ui.cardbreak.protect.energy", "能量"))
			_set_header_text(ColScore, _t("ui.cardbreak.protect.score", "加分"))
			_set_header_text(ColDebuff1, _t("ui.cardbreak.protect.debuff_main", "虚弱"))
			_set_header_text(ColDebuff2, _t("ui.cardbreak.protect.debuff_other", "其他debuff"))
			_set_header_text(ColExtra, _t("ui.cardbreak.protect.extra", "非自保抵挡"))
		"support":
			_set_header_text(ColCardName, _t("ui.cardbreak.support.card", "卡名"))
			_set_header_text(ColCount, _t("ui.cardbreak.support.count", "次数"))
			_set_header_text(ColEnergy, _t("ui.cardbreak.support.energy", "耗费能量"))
			_set_header_text(ColScore, _t("ui.cardbreak.support.score", "加分"))
			_set_header_text(ColDebuff1, _t("ui.cardbreak.support.debuff_main", "名义有效救急能量"))
			_set_header_text(ColDebuff2, _t("ui.cardbreak.support.debuff_other", "策应"))
			_set_header_text(ColExtra, _t("ui.cardbreak.support.extra", "有效策应"))
		_:
			_set_header_text(ColCardName, _t("ui.cardbreak.default.card", "卡名"))
			_set_header_text(ColCount, _t("ui.cardbreak.default.count", "次数"))
			_set_header_text(ColEnergy, _t("ui.cardbreak.default.energy", "能量"))
			_set_header_text(ColScore, _t("ui.cardbreak.default.score", "加分"))
			_set_header_text(ColDebuff1, _t("ui.cardbreak.default.debuff_main", "Debuff1"))
			_set_header_text(ColDebuff2, _t("ui.cardbreak.default.debuff_other", "Debuff2"))
			_set_header_text(ColExtra, _t("ui.cardbreak.default.extra", "额外"))


# ====== 表头点击：切换排序列 / 升降序 ======

func _on_ColCardName_gui_input(event: InputEvent) -> void:
	if _is_header_click(event):
		_toggle_sort("card_name")

func _on_ColCount_gui_input(event: InputEvent) -> void:
	if _is_header_click(event):
		_toggle_sort("count")

func _on_ColEnergy_gui_input(event: InputEvent) -> void:
	if _is_header_click(event):
		_toggle_sort("energy")

func _on_ColScore_gui_input(event: InputEvent) -> void:
	if _is_header_click(event):
		_toggle_sort("score")

func _on_ColDebuff1_gui_input(event: InputEvent) -> void:
	if _is_header_click(event):
		_toggle_sort("debuff_main")

func _on_ColDebuff2_gui_input(event: InputEvent) -> void:
	if _is_header_click(event):
		_toggle_sort("debuff_other")

func _on_ColExtra_gui_input(event: InputEvent) -> void:
	if _is_header_click(event):
		_toggle_sort("extra")


func _on_header_pressed(key: String) -> void:
	_toggle_sort(key)


func _on_header_gui_input(event: InputEvent, key: String) -> void:
	if _is_header_click(event):
		_toggle_sort(key)


func _is_header_click(event: InputEvent) -> bool:
	return event is InputEventMouseButton \
		and event.button_index == MOUSE_BUTTON_LEFT \
		and event.pressed


func _toggle_sort(key: String) -> void:
	if _sort_key == key:
		_sort_asc = not _sort_asc   # 同一列再次点击切换升降序
	else:
		_sort_key = key
		_sort_asc = false           # 新列默认从高到低
	_sort_and_rebuild()


# ====== 本地化：与 RunRting 相同的 cfg 方案 ======

func _detect_lang() -> void:
	var locale := TranslationServer.get_locale()
	var lang := "eng"
	if locale != null and str(locale).to_lower().begins_with("zh"):
		lang = "zhs"
	if _loc_lang == lang and not _loc_table.is_empty():
		return
	_loc_lang = lang
	_loc_table = _load_loc_table_cfg(lang)


func _load_loc_table_cfg(lang: String) -> Dictionary:
	var out: Dictionary = {}
	var res_path := "res://localization/%s.cfg" % lang
	if FileAccess.file_exists(res_path):
		var fa := FileAccess.open(res_path, FileAccess.READ)
		if fa != null:
			return _parse_cfg_table(fa.get_as_text())
		push_warning("[DPS][Loc][CardBreak] failed to open: %s" % res_path)

	# 兜底：尝试从游戏目录 mods/slay-dps-mod/localization 读取
	var exe_dir := OS.get_executable_path().get_base_dir()
	var disk_path := "%s/mods/slay-dps-mod/localization/%s.cfg" % [exe_dir, lang]
	if FileAccess.file_exists(disk_path):
		var fa2 := FileAccess.open(disk_path, FileAccess.READ)
		if fa2 != null:
			return _parse_cfg_table(fa2.get_as_text())
		push_warning("[DPS][Loc][CardBreak] failed to open: %s" % disk_path)

	return out


func _parse_cfg_table(txt: String) -> Dictionary:
	var out: Dictionary = {}
	if txt == null or txt.length() == 0:
		return out
	var lines := txt.split("\n", false)
	for raw in lines:
		var line := str(raw).strip_edges()
		if line == "" or line.begins_with("#") or line.begins_with(";"):
			continue
		if line.begins_with("[") and line.ends_with("]"):
			continue
		var eq := line.find("=")
		if eq < 0:
			continue
		var key := line.substr(0, eq).strip_edges()
		var val := line.substr(eq + 1).strip_edges()
		if key == "":
			continue
		var h := val.find("#")
		var s := val.find(";")
		var cut := -1
		if h >= 0:
			cut = h
		if s >= 0:
			cut = cut if cut >= 0 and cut < s else s
		if cut >= 0:
			val = val.substr(0, cut).strip_edges()
		if val.length() >= 2 and ((val.begins_with("\"") and val.ends_with("\"")) or (val.begins_with("'") and val.ends_with("'"))):
			val = val.substr(1, val.length() - 2)
		val = val.replace("\\n", "\n")
		out[key] = val
	return out


func _t(key: String, fallback: String) -> String:
	_detect_lang()
	if _loc_table.has(key):
		return str(_loc_table[key])
	return fallback
