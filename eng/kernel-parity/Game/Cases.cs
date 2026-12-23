using System;
using System.Runtime.InteropServices;

namespace Tl
{
    public static unsafe class Cases
    {
        public const int Rounds = 20000;
        public static readonly string[] Names = { "Ramp", "Rotate", "Ahead", "Rise", "Gather", "GatherWide", "Lift", "TurnAll", "Marks", "Equal", "Sum", "Look", "Put" };
        const int Big = 1 << 16;

        struct Dice
        {
            ulong _state;
            public Dice(ulong seed) => _state = seed;

            public ulong Bits()
            {
                var z = _state += 0x9E3779B97F4A7C15ul;
                z = (z ^ z >> 30) * 0xBF58476D1CE4E5B9ul;
                z = (z ^ z >> 27) * 0x94D049BB133111EBul;
                return z ^ z >> 31;
            }

            public int Next(int below) => (int)(Bits() % (uint)below);
            public int Next(int from, int below) => from + Next(below - from);
        }

        static byte* New(int bytes)
        {
            var p = (byte*)Marshal.AllocHGlobal(bytes + 512);
            for (var i = 0; i < bytes + 512; i++) p[i] = 0;
            return p + (64 - ((long)p & 63));
        }

        static void Fill(ref Dice dice, void* to, int bytes)
        {
            for (var i = 0; i < bytes; i += 8) *(ulong*)((byte*)to + i) = dice.Bits();
        }

        static void Mix(ulong[] hashes, int kernel, void* data, int bytes)
        {
            var hash = hashes[kernel];
            for (var i = 0; i < bytes; i += 4) hash = (hash ^ *(uint*)((byte*)data + i)) * 0x100000001B3ul;
            hashes[kernel] = hash;
        }

        static PackWord Word(ref Dice dice)
        {
            int second = dice.Next(3, 8), third = second + dice.Next(3, 15 - second - 1 > 3 ? 15 - second - 1 : 4);
            return new PackWord { Sums = (ushort)dice.Next(65536), Rank = (ushort)dice.Next(65536), Second = (byte)second, Third = (byte)Math.Min(third, 15), Key = (byte)dice.Next(16), Slots = 3, Top = (PackTop)dice.Next(3) };
        }

        public static ulong[] Run(bool burst, int rounds)
        {
            var dice = new Dice(7);
            var hashes = new ulong[Names.Length];
            for (var i = 0; i < hashes.Length; i++) hashes[i] = 0xCBF29CE484222325ul;
            ushort* spans = (ushort*)New(Big * 2), cells = (ushort*)New(Big * 2), row = (ushort*)New(Big * 2);
            float* rises = (float*)New(Big * 4), floats = (float*)New(Big * 4);
            int* starts = (int*)New(4096 * 4), ints = (int*)New(Big * 4), wide = (int*)New(Big * 4);
            var table = New(8 * Big);
            for (var n = 0; n < rounds; n++)
            {
                if (n % 50 == 0)
                {
                    Fill(ref dice, spans, Big * 2);
                    Fill(ref dice, table, 8 * Big);
                    for (var i = 0; i < Big; i++)
                    {
                        var kind = dice.Next(45);
                        *(uint*)(rises + i) = kind < 9 ? 0x80000000u : kind < 13 ? (uint)dice.Next(1 << 23) : (uint)dice.Next(110, 134) << 23 | (uint)dice.Next(1 << 23) | (uint)dice.Next(2) << 31;
                    }
                }
                var word = Word(ref dice);
                int duration = 1 + dice.Next(700), now = dice.Next(duration), count = 1 + dice.Next(100), columns = 1 + dice.Next(40), back = dice.Next(2);

                if (burst) Probe.Ramp(ints, duration, now, 5, back); else PackKernels.Ramp(ints, duration, now, 5, back != 0);
                Mix(hashes, 0, ints, duration * 4);

                if (burst) Probe.Rotate(spans, row, duration, now, back); else PackKernels.Rotate(spans, row, duration, now, back != 0);
                row[duration] = 0;
                Mix(hashes, 1, row, duration * 2);

                for (var i = 0; i < count; i++) starts[i] = dice.Next(Big - 64);
                if (burst) Probe.Ahead(starts, count, (byte*)&word, spans, row); else PackKernels.Ahead(starts, count, in word, spans, row);
                Mix(hashes, 2, row, 4 * KindPack.Ahead * 2);
                if (burst) Probe.Rise(starts, count, rises, floats); else PackKernels.Ahead(starts, count, rises, floats);
                Mix(hashes, 3, floats, KindPack.Ahead * 4);

                for (var i = 0; i < columns * 64; i++)
                {
                    cells[i] = (ushort)dice.Next(65536);
                    wide[i] = dice.Next(Big);
                }
                if (burst) Probe.Gather(cells, columns, (byte*)&word, spans, row); else PackKernels.Gather(cells, columns, in word, spans, row);
                Mix(hashes, 4, row, 512);
                if (burst) Probe.GatherWide(wide, columns, (byte*)&word, spans, row); else PackKernels.Gather(wide, columns, in word, spans, row);
                Mix(hashes, 5, row, 512);
                if (burst) Probe.Lift(cells, columns, rises, floats); else PackKernels.Gather(cells, columns, rises, floats);
                Mix(hashes, 6, floats, 256);

                var turned = 1 + dice.Next(KindPack.Ahead);
                Fill(ref dice, cells, 64 * 4 * KindPack.Ahead * 2);
                if (burst) Probe.TurnAll(cells, (byte*)row, 512, turned); else PackKernels.TurnAll(cells, (byte*)row, 512, turned);
                Mix(hashes, 7, row, 512 * turned);

                var at = dice.Next(4) * 64;
                var mark = (uint)(1 << dice.Next(16) | 1 << dice.Next(16)) << 16 | (uint)at;
                var mask = burst ? Probe.Marks((byte*)spans, mark) : PackKernels.Marks((byte*)spans, mark);
                Mix(hashes, 8, &mask, 8);
                var value = spans[at + dice.Next(64)];
                mask = burst ? Probe.Equal(spans + at, value) : PackKernels.Equal(spans + at, value);
                Mix(hashes, 9, &mask, 8);

                var field = new PackField { Count = 1 + dice.Next(9), Mask = 0xFFFF, Scale = dice.Next(2) == 0 ? 0 : (1 + dice.Next(1 << 20)) / 1048576f };
                if (field.Count == 1) field.Mask = (uint)dice.Next(65536);
                for (var i = 0; i < 9; i++)
                {
                    field.Ref[i] = (ushort)(dice.Next(20) * 64);
                    field.Up[i] = (byte)dice.Next(16);
                }
                var rows = dice.Next(2) == 0 ? ~0ul : dice.Bits();
                var minus = (uint)dice.Next(512);
                if (burst) Probe.Sum(spans, (byte*)&field, minus, rows, ints); else PackKernels.Sum(spans, &field, minus, rows, ints);
                for (var i = 0; i < 64; i++)
                    if ((rows >> i & 1) == 0) ints[i] = 0;
                Mix(hashes, 10, ints, 256);

                if (burst) Probe.Look(spans + at, table, 4, ints); else PackKernels.Look(spans + at, table, 4, ints);
                Mix(hashes, 11, ints, 256);

                var size = 1 << dice.Next(3);
                var stride = size == 4 && dice.Next(2) == 0 ? 4 : 12;
                for (var i = 0; i < 256; i++) ints[i] = 0;
                if (burst) Probe.Put(table, size, rows, (byte*)ints, stride); else PackKernels.Put(table, size, rows, (byte*)ints, stride);
                Mix(hashes, 12, ints, 800);
            }
            return hashes;
        }
    }
}
