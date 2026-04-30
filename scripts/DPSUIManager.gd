extends CanvasLayer

var card_scene: PackedScene = preload("res://PlayerScoreCard.tscn")

@onready var container: VBoxContainer = $CardContainer

# === 拖拽缩放相关状态 ===
var _is_resizing: bool = false
var _resize_start_mouse: Vector2
var _resize_start_scale: Vector2
var _min_scale: float = 1.0
var _max_scale: float = 2.0
var _resize_margin: float = 8.0

func _ready() -> void:
	visible = true
	# 这里只保持可见，具体的玩家名单与总血量由 C# 在战斗开始时调用 SetupCombatUI 传入
	# 记录初始缩放作为最小尺寸，最大尺寸为当前的两倍
	_min_scale = scale.x
	_max_scale = _min_scale * 2.0

# --- 核心 API：供 C# 或 测试脚本调用 ---
func UpdatePlayerScore(p_name: String, data: Dictionary) -> void:
	if container == null:
		print("[DPS-Debug][UIManager] UpdatePlayerScore 跳过：container 为 null")
		return
	# 根据节点名字找到对应的卡片
	var card = container.find_child("Card_" + p_name, true, false)
	var is_turn_end_refresh: bool = data.has("RunRting")
	if is_turn_end_refresh:
		print("[DPS-Debug][UIManager] UpdatePlayerScore 本帧为回合结束刷新（含 RunRting）玩家=%s" % p_name)

	# 【核心防御】如果卡片不存在，说明是新入场玩家，立刻就地生成卡片！
	if card == null:
		print("[DpsuiManager] 动态补发新卡片: ", p_name)
		card = card_scene.instantiate()
		container.add_child(card)
		card.name = "Card_" + p_name
		var name_label = card.find_child("Name", true, false)
		if name_label:
			name_label.text = str(p_name)

	# 实时同步最新阈值给卡片的变量
	if data.has("OffenseThreshold") and "offenseThreshold" in card:
		card.offenseThreshold = float(data["OffenseThreshold"])
	if data.has("DefenseThreshold") and "protectThreshold" in card:
		card.protectThreshold = float(data["DefenseThreshold"])
	if data.has("SupportThreshold") and "supportThreshold" in card:
		card.supportThreshold = float(data["SupportThreshold"])

	# 1. 更新玩家真实名称 (Steam Name)
	if data.has("DisplayName"):
		var name_label = card.find_child("Name", true, false)
		if name_label:
			name_label.text = str(data["DisplayName"])
			
	# 2. 动态加载原生职业头像
	if data.has("ClassId"):
		var avatar_rect = card.find_child("Avatar", true, false)
		if avatar_rect is TextureRect:
			# 拼凑原生头像路径，例如 res://images/ui/top_panel/character_icon_ironclad.png
			var class_str = str(data["ClassId"]).to_lower()
			var icon_path = "res://images/ui/top_panel/character_icon_%s.png" % class_str
			if ResourceLoader.exists(icon_path):
				avatar_rect.texture = load(icon_path)
			else:
				print("[DpsuiManager] 找不到头像资源: ", icon_path)

	# 探针：确认 Godot 收到的数值与阈值，便于核对进度条比例
	var total_out = data.get("DirectDamageDealt", 0) + data.get("EffectivePoisonDamage", 0) + data.get("EffectiveDoomDamage", 0) + data.get("SupportDamageDealt", 0)
	var off_th = data.get("OffenseThreshold", 100.0)
	print("[UI-Debug] 卡片 ", p_name, " 收到更新 | 总输出值: ", total_out, " | 输出阈值(满管): ", off_th)

	if card == null:
		print("[DPS-Debug][UIManager] UpdatePlayerScore 异常：卡片仍为 null，无法 UpdateUI 玩家=%s" % p_name)
	elif card.has_method("UpdateUI"):
		card.UpdateUI(data)
	else:
		print("[DPS-Debug][UIManager] UpdatePlayerScore 卡片无 UpdateUI 方法 玩家=%s" % p_name)

	# 按整局贡献值 rting 从大到小排序卡片
	if container != null and container.get_child_count() > 1:
		var children: Array = container.get_children()
		var order_before: Array = []
		for c in children:
			var name_str: String = c.name if c != null else "<null>"
			var r: float = c.get_run_rting() if c.has_method("get_run_rting") else -1.0
			order_before.append("%s(%.2f)" % [name_str, r])
		children.sort_custom(func(a, b):
			var ra: float = a.get_run_rting() if a.has_method("get_run_rting") else 0.0
			var rb: float = b.get_run_rting() if b.has_method("get_run_rting") else 0.0
			return ra > rb
		)
		for i in range(children.size()):
			container.move_child(children[i], i)
		var order_after: Array = []
		for c in container.get_children():
			var name_str: String = c.name if c != null else "<null>"
			var r: float = c.get_run_rting() if c.has_method("get_run_rting") else -1.0
			order_after.append("%s(%.2f)" % [name_str, r])
		print("[DPS-Rting][UIManager] 排序完成 更新玩家=%s | 排序前: %s | 排序后: %s" % [p_name, str(order_before), str(order_after)])
	elif container != null and container.get_child_count() <= 1:
		print("[DPS-Rting][UIManager] 跳过排序：卡片数=%d" % container.get_child_count())

func SetupCombatUI(player_names: Array, offense_threshold: float, protect_threshold: float, support_threshold: float) -> void:
	print("[DpsuiManager] 成功接收到 C# 初始化指令！名单: ", player_names)
	if container == null:
		print("[DpsuiManager] 错误：CardContainer 尚未准备好！")
		return
	
	for child in container.get_children():
		child.queue_free()

	# 【修复警告】将 name 改为 p_name，避免 shadowing Node.name
	for p_name in player_names:
		var card = card_scene.instantiate()
		container.add_child(card)
		card.name = "Card_%s" % str(p_name)

		# 寻找名字 Label 并写入
		var name_label = card.find_child("Name", true, false)
		if name_label:
			name_label.text = str(p_name)

		# 将三条能量条的阈值从 C# 传入
		if "offenseThreshold" in card:
			card.offenseThreshold = offense_threshold
		if "protectThreshold" in card:
			card.protectThreshold = protect_threshold
		if "supportThreshold" in card:
			card.supportThreshold = support_threshold

var _is_testing: bool = false
# 初始化一个全零的账本，用于持续累加
var _st = {
	"d": 0.0, "p": 0.0, "g": 0.0, # Offense: Direct, Poison, Gold
	"b": 0.0, "v": 0.0,           # Protect: Block, Prevented
	"e": 0,   "dr": 0             # Support: Energy, Draws
}

func _input(event: InputEvent) -> void:
	# 1) 键盘：Tab 折叠面板
	if event is InputEventKey and event.pressed and not event.echo:		
		if event.keycode == KEY_TAB:
			visible = not visible
			print("[DPSMod][Input][GDScript] Toggle Tab pressed, panel visible =", visible)

	# 2) 鼠标：拖拽右下角缩放 UI
	if container == null:
		return

	if event is InputEventMouseButton and event.button_index == MOUSE_BUTTON_LEFT:
		if event.pressed:
			var mouse_pos: Vector2 = event.position
			var rect: Rect2 = container.get_global_rect()
			var in_resize_zone: bool = (
				mouse_pos.x >= rect.position.x + rect.size.x - _resize_margin
				and mouse_pos.y >= rect.position.y + rect.size.y - _resize_margin
			)
			if in_resize_zone:
				_is_resizing = true
				_resize_start_mouse = mouse_pos
				_resize_start_scale = scale
				get_viewport().set_input_as_handled()
		else:
			_is_resizing = false

	elif event is InputEventMouseMotion:
		var mouse_pos: Vector2 = event.position
		var rect: Rect2 = container.get_global_rect()
		var in_zone: bool = (
			mouse_pos.x >= rect.position.x + rect.size.x - _resize_margin
			and mouse_pos.y >= rect.position.y + rect.size.y - _resize_margin
		)

		# 非拖拽时，仅更新鼠标指针形状
		if not _is_resizing:
			if in_zone:
				get_viewport().set_default_cursor_shape(DisplayServer.CURSOR_FDIAGSIZE)
			else:
				get_viewport().set_default_cursor_shape(DisplayServer.CURSOR_ARROW)

		# 拖拽中：根据鼠标位移缩放整个 CanvasLayer
		if _is_resizing:
			var delta: Vector2 = mouse_pos - _resize_start_mouse
			var base_width: float = max(container.size.x, 1.0)
			var factor: float = 1.0 + (delta.x / base_width)
			if factor < 0.1:
				factor = 0.1
			var target_scale: float = clamp(_resize_start_scale.x * factor, _min_scale, _max_scale)
			scale = Vector2(target_scale, target_scale)
			get_viewport().set_input_as_handled()
