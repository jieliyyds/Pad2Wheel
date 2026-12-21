using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace G7Probe
{
    internal sealed class Controller
    {
        private static readonly Func<uint, Pad?> ReadSlot = Pad.ReadSlot;
        private int slot = -1;
        internal int BoundSlot { get { return slot; } }

        internal void Bind()
        {
            int found = -1;
            for (int attempt = 0; attempt < 8; attempt++)
            {
                Pad unused;
                found = Pad.Single(ReadSlot, out unused);
                if (found >= 0) { slot = found; return; }
                if (found == -2) break;
                if (attempt < 7) Thread.Sleep(150);
            }
            if (found == -2) throw new UserIssue("有多个 Xbox 手柄。只保留 G7 Pro 后再测。");
            throw new XboxInputAbsent();
        }

        internal bool Read(out Pad pad)
        {
            bool ignored;
            return Read(out pad, out ignored);
        }

        internal bool Read(out Pad pad, out bool differentOrMultiple)
        {
            int current = Pad.Single(ReadSlot, out pad);
            differentOrMultiple = current == -2 || (current >= 0 && current != slot);
            if (slot >= 0 && slot == current) return true;
            pad = new Pad();
            return false;
        }
    }

    internal sealed class XboxInputAbsent : UserIssue
    {
        internal XboxInputAbsent() : base("Xbox 接口还没有找到手柄。") { }
    }

    internal class UserIssue : Exception
    {
        internal UserIssue(string message) : base(message) { }
    }

    internal struct Pad
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct State
        {
            internal uint Packet;
            internal ushort Keys;
            internal byte Left, Right;
            internal short LX, LY, RX, RY;
        }

        [DllImport("xinput1_4.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint XInputGetState(uint index, out State state);

        internal byte Throttle, Brake;
        internal uint Buttons;
        private static readonly ushort[] Mapping = {
            0x1000, 0x2000, 0x4000, 0x8000, 0x0100, 0x0200, 0x0010, 0x0020,
            0x0040, 0x0080, 0x0001, 0x0002, 0x0004, 0x0008
        };

        internal static int Single(Func<uint, Pad?> readSlot, out Pad pad)
        {
            pad = new Pad();
            int found = -1;
            for (uint i = 0; i < 4; i++)
            {
                Pad? state = readSlot(i);
                if (!state.HasValue) continue;
                if (found != -1) { pad = new Pad(); return -2; }
                found = (int)i;
                pad = state.Value;
            }
            return found;
        }

        internal static Pad? ReadSlot(uint slot)
        {
            State state;
            uint code = XInputGetState(slot, out state);
            if (code == 1167) return null;
            if (code != 0) throw new UserIssue("Windows 手柄读取错误，代码 " + code + "。");
            return From(state.Right, state.Left, state.Keys);
        }

        internal static Pad From(byte rt, byte lt, ushort flags)
        {
            var pad = new Pad { Throttle = rt, Brake = lt };
            for (int b = 0; b < Mapping.Length; b++)
                if ((flags & Mapping[b]) != 0) pad.Buttons |= 1u << b;
            return pad;
        }
    }
}
