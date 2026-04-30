using Godot;
using System;

namespace MegaCrit.Sts2.Mods.DPS
{
    public partial class DpsInputHandler : Node
    {
        private Control _target = null!;
        private bool _isDragging = false;
        private Vector2 _dragOffset;

        // 默认快捷键设定为 Tab
        private Key _toggleKey = Key.Tab;

        // 初始化，绑定要操作的 UI 容器
        public void Init(Control target)
        {
            _target = target;

            // 【极其关键】必须让容器接收鼠标事件，否则无法拖拽
            _target.MouseFilter = Control.MouseFilterEnum.Stop;

            // 订阅 Godot 的 GUI 输入事件进行拖拽检测
            _target.GuiInput += OnGuiInput;

            // 初始化时加载本地配置文件
            LoadConfig();

            // 确保本节点可以收到全局输入回调
            SetProcessInput(true);
            SetProcessUnhandledInput(true);

            GD.Print($"[DPSMod][Input] DpsInputHandler.Init called for target={_target.Name}, MouseFilter={_target.MouseFilter}");
        }

        private void LoadConfig()
        {
            // 使用 Godot 的 user:// 路径，确保无论游戏装在哪都有读写权限
            string configPath = "user://dps_mod_config.cfg";
            var config = new ConfigFile();

            // 尝试加载配置文件
            Error err = config.Load(configPath);
            if (err != Error.Ok)
            {
                // 如果文件不存在，则创建它并写入默认值 Tab
                config.SetValue("Input", "ToggleKey", "Tab");
                config.Save(configPath);
                GD.Print("[DPSMod] 已生成默认配置文件: " + configPath);
            }
            else
            {
                // 读取配置中的字符串，如果没找到则默认给 Tab
                string keyStr = (string)config.GetValue("Input", "ToggleKey", "Tab");

                // 尝试将读取到的字符串转换为 Godot.Key 枚举
                if (Enum.TryParse<Key>(keyStr, true, out Key parsedKey))
                {
                    _toggleKey = parsedKey;
                    GD.Print($"[DPSMod] 已加载自定义快捷键: {_toggleKey}");
                }
                else
                {
                    GD.PrintErr($"[DPSMod] 配置的快捷键 '{keyStr}' 无效，将回退使用默认键 Tab。");
                }
            }
        }

        private void OnGuiInput(InputEvent @event)
        {
            // 1. 监听鼠标左键按下和抬起
            if (@event is InputEventMouseButton mb && mb.ButtonIndex == MouseButton.Left)
            {
                GD.Print($"[DPSMod][Input] MouseButton button={mb.ButtonIndex} pressed={mb.Pressed} pos={mb.Position}");
                if (mb.Pressed)
                {
                    _isDragging = true;
                    // 记录鼠标点击位置与面板左上角的距离差
                    _dragOffset = _target.GetGlobalMousePosition() - _target.GlobalPosition;
                }
                else
                {
                    _isDragging = false;
                }
            }
            // 2. 监听鼠标移动（只有在按住时才生效）
            else if (@event is InputEventMouseMotion && _isDragging)
            {
                GD.Print($"[DPSMod][Input] MouseMotion while dragging, global_mouse={_target.GetGlobalMousePosition()}");
                // 实时更新面板位置，跟随鼠标
                _target.GlobalPosition = _target.GetGlobalMousePosition() - _dragOffset;
            }
        }

        // 3. 监听全局键盘事件（实现快捷键折叠）——使用 UnhandledInput，保证非 UI 捕获的按键也能收到
        public override void _UnhandledInput(InputEvent @event)
        {
            // 确保是按键按下，且不是长按的重复触发 (Echo)
            if (@event is InputEventKey keyEvent && keyEvent.Pressed && !keyEvent.Echo)
            {
                GD.Print($"[DPSMod][Input] Key pressed keycode={keyEvent.Keycode}, toggleKey={_toggleKey}");

                // 匹配配置文件中读取的自定义快捷键
                if (keyEvent.Keycode == _toggleKey && _target != null)
                {
                    _target.Visible = !_target.Visible;
                    GD.Print($"[DPSMod][Input] Toggle key matched, target.Visible={_target.Visible}");
                }
            }
        }
    }
}

