using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Logging;
using HarmonyLib;
using Godot;
using MegaCrit.Sts2.Mods.DPS;

namespace DPSModMain;

// 参考官方规范：Mod 从此入口初始化
[ModInitializer("Initialize")]
public static class DPSModPlugin
{
    public static void Initialize()
    {
        Log.Warn("SlayDPSMod 初始化开始...");

        // 1. 载入 UI 资源包
        // 如果 UI 资源已经打进 SlayDPSMod.pck，这一行可以保持注释，避免路径冲突
        // ProjectSettings.LoadResourcePack("dps_ui.pck");

        // 2. 实例化 dpsui_manager.tscn，并直接挂到 Root（根节点本身是 CanvasLayer）
        try
        {
            // 统一使用与编辑器一致的场景路径
            var scene = ResourceLoader.Load<PackedScene>("res://dpsui_manager.tscn");
            if (scene != null)
            {
                var tree = Engine.GetMainLoop() as SceneTree;
                if (tree != null)
                {
                    // 实例化 UI 场景（根节点为 CanvasLayer）
                    Node uiInstance = scene.Instantiate();

                    // 保证名称与其他脚本查找路径一致
                    uiInstance.Name = "DpsuiManager";

                    // 根是 CanvasLayer：强制可见并放到最顶层 Layer，并显式关闭跟随视口
                    if (uiInstance is CanvasLayer cl)
                    {
                        cl.Visible = true;
                        cl.Layer = 128;
                        cl.FollowViewportEnabled = false;
                    }
                    else
                    {
                        // 兜底：如果将来场景根不是 CanvasLayer，也强制 visible=true
                        uiInstance.Set("visible", true);
                    }

                    // === 延迟布局：等节点进树（Ready 触发）后再设置锚点和 MouseFilter ===
                    uiInstance.Ready += () =>
                    {
                        try
                        {
                            // 1. 再次确保 CanvasLayer 不跟随视口（防止 UI 漂移）
                            if (uiInstance is CanvasLayer readyCl)
                                readyCl.FollowViewportEnabled = false;

                            // 2. 将 CanvasLayer 下所有 Control 节点的 MouseFilter 设为 Ignore，避免挡住游戏交互
                            SetMouseFilterRecursive(uiInstance);

                            // 3. 精准定位到根下的 CardContainer（与 GDScript 中 $CardContainer 一致），并锁定到右上角
                            if (uiInstance.GetNode("CardContainer") is Control container)
                            {
                                // 给一个合理的最小尺寸，防止内容为空时坍缩
                                if (container.CustomMinimumSize == Vector2.Zero)
                                    container.CustomMinimumSize = new Vector2(400, 200);

                                // 使用布局预设：锚定到右上角
                                container.SetAnchorsPreset(Control.LayoutPreset.TopRight);

                                // 右边留 30px 边距
                                container.OffsetRight = -30f;
                                // 左边 = 右边再往左一个自身宽度
                                container.OffsetLeft = -30f - container.CustomMinimumSize.X;

                                // 向下偏移 200px，避开原生右上角 UI
                                container.OffsetTop = 200f;
                                container.OffsetBottom = 200f + container.CustomMinimumSize.Y;

                                GD.Print($"[DPSMod] 锚点已锁死到右上角。当前位置: {container.GlobalPosition}");

                                // 挂载交互处理器：支持拖拽 + 快捷键折叠（默认 Tab，可在 user://dps_mod_config.cfg 中自定义）
                                var inputHandler = new MegaCrit.Sts2.Mods.DPS.DpsInputHandler();
                                container.AddChild(inputHandler);
                                inputHandler.Init(container);
                                GD.Print("[DPSMod] 交互模块加载完成 (支持拖拽与自定义快捷键)");
                            }
                        }
                        catch (Exception ex)
                        {
                            GD.PrintErr($"DpsuiManager layout update failed: {ex}");
                        }
                    };

                    // 直接把 CanvasLayer 根节点挂到 Root（使用 CallDeferred 避免初始化阶段 Root 忙碌）
                    tree.Root.CallDeferred("add_child", uiInstance);
                    Log.Info("SlayDPSMod UI 场景已挂载为 Root 子节点 'DpsuiManager' (CanvasLayer layer=128)，布局在 Ready 后调整到右上角。");
                }
                else
                {
                    Log.Warn("SceneTree 为 null，无法挂载 SlayDPSMod UI。");
                }
            }
            else
            {
                Log.Warn("无法加载场景资源 res://SlayDPSMod.tscn。");
            }
        }
        catch (Exception ex)
        {
            Log.Error($"加载 SlayDPSMod UI 时发生异常: {ex}");
        }

        // 3. 启动 Harmony 补丁，注入战斗统计逻辑
        var harmony = new Harmony("com.yourname.dpsmod");
        harmony.PatchAll();

        Log.Warn("SlayDPSMod 初始化完成，Harmony 补丁已注入。");
    }

    private static void SetMouseFilterRecursive(Node node)
    {
        if (node is Control c)
        {
            // 允许名字 Label 接收鼠标事件，用于显示贡献值 Tooltip
            if (c.Name == "Name")
                c.MouseFilter = Control.MouseFilterEnum.Stop;
            else
                c.MouseFilter = Control.MouseFilterEnum.Ignore;
        }

        foreach (Node child in node.GetChildren())
            SetMouseFilterRecursive(child);
    }
}