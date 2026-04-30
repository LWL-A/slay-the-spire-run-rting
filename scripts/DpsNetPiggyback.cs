using System;
using System.Collections.Generic;
using System.Text;
using Godot;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game.Flavor;
using MegaCrit.Sts2.Core.Multiplayer.Transport;
using MegaCrit.Sts2.Core.Runs;

namespace MegaCrit.Sts2.Mods.DPS
{
    /// <summary>
    /// 使用已有的 ReactionMessage 作为“载体”来同步 JSON 数据，避免自定义 INetMessage 破坏消息 ID 表。
    ///
    /// v2 协议（高密度版）：
    /// - 约定一个不会被原生 UI 使用到的 ReactionType 作为“DPS_SYNC”标识；
    /// - JSON 使用 UTF8 编码，前 4 字节写入长度（little-endian），后面跟实际 payload；
    /// - 每个 ReactionMessage.normalizedPosition.x/y 各携带 4 个“原始字节”（共 8 字节），
    ///   通过 BitConverter.Int32BitsToSingle / SingleToInt32Bits 在 float 与 uint 之间重解释位模式；
    /// - 末尾发送一帧“结束包”：normalizedPosition = (isFinal ? 1f : 0f, float.NaN)；
    /// - 客户端见到 Y 为 NaN 即认为一段流结束，按前 4 个字节截断真实长度后反序列化 JSON。
    /// </summary>
    internal static class DpsNetPiggyback
    {
        // 选择一个极端值作为“本 Mod 专属 ReactionType”
        private const int DpsReactionTypeValue = 9999;

        // ReactionMessage.type 的类型是全局枚举 MegaCrit.Sts2.Core.Entities.Multiplayer.ReactionType
        private static readonly MegaCrit.Sts2.Core.Entities.Multiplayer.ReactionType DpsReactionType =
            (MegaCrit.Sts2.Core.Entities.Multiplayer.ReactionType)DpsReactionTypeValue;

        // 每个客户端本地维护一个缓冲区，按 senderId 分流（原始字节流）
        private static readonly Dictionary<ulong, List<byte>> _buffers = new Dictionary<ulong, List<byte>>();

        public static void SendJson(string json, bool isFinal)
        {
            if (string.IsNullOrEmpty(json))
                return;

            var svc = RunManager.Instance.NetService;
            if (svc == null || svc.Type == NetGameType.Singleplayer)
                return;

            byte[] payload = Encoding.UTF8.GetBytes(json);

            // 在前 4 个字节写入真实长度，避免末尾补零破坏 JSON
            int len = payload.Length;
            byte[] lengthBytes = BitConverter.GetBytes(len); // little-endian

            byte[] buffer = new byte[4 + len];
            Buffer.BlockCopy(lengthBytes, 0, buffer, 0, 4);
            Buffer.BlockCopy(payload, 0, buffer, 4, len);

            int idx = 0;
            while (idx < buffer.Length)
            {
                // X 载荷的 4 个字节
                byte x0 = buffer[idx];
                byte x1 = (idx + 1 < buffer.Length) ? buffer[idx + 1] : (byte)0;
                byte x2 = (idx + 2 < buffer.Length) ? buffer[idx + 2] : (byte)0;
                byte x3 = (idx + 3 < buffer.Length) ? buffer[idx + 3] : (byte)0;

                uint xBits = (uint)(x0 | (x1 << 8) | (x2 << 16) | (x3 << 24));
                float x = BitConverter.Int32BitsToSingle((int)xBits);

                // Y 载荷的 4 个字节
                byte y0 = (idx + 4 < buffer.Length) ? buffer[idx + 4] : (byte)0;
                byte y1 = (idx + 5 < buffer.Length) ? buffer[idx + 5] : (byte)0;
                byte y2 = (idx + 6 < buffer.Length) ? buffer[idx + 6] : (byte)0;
                byte y3 = (idx + 7 < buffer.Length) ? buffer[idx + 7] : (byte)0;

                uint yBits = (uint)(y0 | (y1 << 8) | (y2 << 16) | (y3 << 24));
                float y = BitConverter.Int32BitsToSingle((int)yBits);

                var msg = new ReactionMessage
                {
                    type = DpsReactionType,
                    normalizedPosition = new Vector2(x, y)
                };

                svc.SendMessage(msg);
                idx += 8;
            }

            // 结束标记包：Y = NaN，X 仅携带 isFinal 标记（0 或 1）
            svc.SendMessage(new ReactionMessage
            {
                type = DpsReactionType,
                normalizedPosition = new Vector2(isFinal ? 1f : 0f, float.NaN)
            });
        }

        public static void OnReactionMessageReceived(ReactionMessage msg, ulong senderId)
        {
            try
            {
                if (msg.type != DpsReactionType)
                {
                    // 不是我们 Mod 的 Reaction，忽略
                    return;
                }

                if (!_buffers.TryGetValue(senderId, out var list))
                {
                    list = new List<byte>(256);
                    _buffers[senderId] = list;
                }

                // 结束包：Y = NaN，解析并分发 JSON
                if (float.IsNaN(msg.normalizedPosition.Y))
                {
                    if (list.Count < 4)
                    {
                        list.Clear();
                        return;
                    }

                    byte[] all = list.ToArray();
                    list.Clear();

                    int len = BitConverter.ToInt32(all, 0);
                    if (len <= 0 || len > all.Length - 4)
                        return;

                    string json = Encoding.UTF8.GetString(all, 4, len);
                    if (string.IsNullOrEmpty(json))
                        return;

                    // 约定：结束包的 X=1 表示最终结算；0 表示回合同步
                    bool isFinal = msg.normalizedPosition.X >= 0.5f;

                    if (isFinal)
                        DPSLedger.Instance.OnReceiveSyncedStats(json);
                    else
                        DPSLedger.Instance.OnReceiveTurnSync(json);

                    return;
                }

                // 普通数据包：每个分量各解出 4 个字节
                float x = msg.normalizedPosition.X;
                float y = msg.normalizedPosition.Y;

                uint xBits = (uint)BitConverter.SingleToInt32Bits(x);
                uint yBits = (uint)BitConverter.SingleToInt32Bits(y);

                list.Add((byte)(xBits & 0xFF));
                list.Add((byte)((xBits >> 8) & 0xFF));
                list.Add((byte)((xBits >> 16) & 0xFF));
                list.Add((byte)((xBits >> 24) & 0xFF));

                list.Add((byte)(yBits & 0xFF));
                list.Add((byte)((yBits >> 8) & 0xFF));
                list.Add((byte)((yBits >> 16) & 0xFF));
                list.Add((byte)((yBits >> 24) & 0xFF));
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[DPSNetPiggyback] Failed to process ReactionMessage from {senderId}: {ex}");
            }
        }
    }
}

