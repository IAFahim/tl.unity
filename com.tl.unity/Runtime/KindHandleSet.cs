using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;

namespace Tl.Unity
{
    public unsafe struct KindHandleSet
    {
        public const int Capacity = 64;

        public DynamicComponentTypeHandle E0;
        public DynamicComponentTypeHandle E1;
        public DynamicComponentTypeHandle E2;
        public DynamicComponentTypeHandle E3;
        public DynamicComponentTypeHandle E4;
        public DynamicComponentTypeHandle E5;
        public DynamicComponentTypeHandle E6;
        public DynamicComponentTypeHandle E7;
        public DynamicComponentTypeHandle E8;
        public DynamicComponentTypeHandle E9;
        public DynamicComponentTypeHandle E10;
        public DynamicComponentTypeHandle E11;
        public DynamicComponentTypeHandle E12;
        public DynamicComponentTypeHandle E13;
        public DynamicComponentTypeHandle E14;
        public DynamicComponentTypeHandle E15;
        public DynamicComponentTypeHandle E16;
        public DynamicComponentTypeHandle E17;
        public DynamicComponentTypeHandle E18;
        public DynamicComponentTypeHandle E19;
        public DynamicComponentTypeHandle E20;
        public DynamicComponentTypeHandle E21;
        public DynamicComponentTypeHandle E22;
        public DynamicComponentTypeHandle E23;
        public DynamicComponentTypeHandle E24;
        public DynamicComponentTypeHandle E25;
        public DynamicComponentTypeHandle E26;
        public DynamicComponentTypeHandle E27;
        public DynamicComponentTypeHandle E28;
        public DynamicComponentTypeHandle E29;
        public DynamicComponentTypeHandle E30;
        public DynamicComponentTypeHandle E31;
        public DynamicComponentTypeHandle E32;
        public DynamicComponentTypeHandle E33;
        public DynamicComponentTypeHandle E34;
        public DynamicComponentTypeHandle E35;
        public DynamicComponentTypeHandle E36;
        public DynamicComponentTypeHandle E37;
        public DynamicComponentTypeHandle E38;
        public DynamicComponentTypeHandle E39;
        public DynamicComponentTypeHandle E40;
        public DynamicComponentTypeHandle E41;
        public DynamicComponentTypeHandle E42;
        public DynamicComponentTypeHandle E43;
        public DynamicComponentTypeHandle E44;
        public DynamicComponentTypeHandle E45;
        public DynamicComponentTypeHandle E46;
        public DynamicComponentTypeHandle E47;
        public DynamicComponentTypeHandle E48;
        public DynamicComponentTypeHandle E49;
        public DynamicComponentTypeHandle E50;
        public DynamicComponentTypeHandle E51;
        public DynamicComponentTypeHandle E52;
        public DynamicComponentTypeHandle E53;
        public DynamicComponentTypeHandle E54;
        public DynamicComponentTypeHandle E55;
        public DynamicComponentTypeHandle E56;
        public DynamicComponentTypeHandle E57;
        public DynamicComponentTypeHandle E58;
        public DynamicComponentTypeHandle E59;
        public DynamicComponentTypeHandle E60;
        public DynamicComponentTypeHandle E61;
        public DynamicComponentTypeHandle E62;
        public DynamicComponentTypeHandle E63;
        public DynamicComponentTypeHandle A0;
        public DynamicComponentTypeHandle A1;
        public DynamicComponentTypeHandle A2;
        public DynamicComponentTypeHandle A3;
        public DynamicComponentTypeHandle A4;
        public DynamicComponentTypeHandle A5;
        public DynamicComponentTypeHandle A6;
        public DynamicComponentTypeHandle A7;
        public DynamicComponentTypeHandle A8;
        public DynamicComponentTypeHandle A9;
        public DynamicComponentTypeHandle A10;
        public DynamicComponentTypeHandle A11;
        public DynamicComponentTypeHandle A12;
        public DynamicComponentTypeHandle A13;
        public DynamicComponentTypeHandle A14;
        public DynamicComponentTypeHandle A15;
        public DynamicComponentTypeHandle A16;
        public DynamicComponentTypeHandle A17;
        public DynamicComponentTypeHandle A18;
        public DynamicComponentTypeHandle A19;
        public DynamicComponentTypeHandle A20;
        public DynamicComponentTypeHandle A21;
        public DynamicComponentTypeHandle A22;
        public DynamicComponentTypeHandle A23;
        public DynamicComponentTypeHandle A24;
        public DynamicComponentTypeHandle A25;
        public DynamicComponentTypeHandle A26;
        public DynamicComponentTypeHandle A27;
        public DynamicComponentTypeHandle A28;
        public DynamicComponentTypeHandle A29;
        public DynamicComponentTypeHandle A30;
        public DynamicComponentTypeHandle A31;
        public DynamicComponentTypeHandle A32;
        public DynamicComponentTypeHandle A33;
        public DynamicComponentTypeHandle A34;
        public DynamicComponentTypeHandle A35;
        public DynamicComponentTypeHandle A36;
        public DynamicComponentTypeHandle A37;
        public DynamicComponentTypeHandle A38;
        public DynamicComponentTypeHandle A39;
        public DynamicComponentTypeHandle A40;
        public DynamicComponentTypeHandle A41;
        public DynamicComponentTypeHandle A42;
        public DynamicComponentTypeHandle A43;
        public DynamicComponentTypeHandle A44;
        public DynamicComponentTypeHandle A45;
        public DynamicComponentTypeHandle A46;
        public DynamicComponentTypeHandle A47;
        public DynamicComponentTypeHandle A48;
        public DynamicComponentTypeHandle A49;
        public DynamicComponentTypeHandle A50;
        public DynamicComponentTypeHandle A51;
        public DynamicComponentTypeHandle A52;
        public DynamicComponentTypeHandle A53;
        public DynamicComponentTypeHandle A54;
        public DynamicComponentTypeHandle A55;
        public DynamicComponentTypeHandle A56;
        public DynamicComponentTypeHandle A57;
        public DynamicComponentTypeHandle A58;
        public DynamicComponentTypeHandle A59;
        public DynamicComponentTypeHandle A60;
        public DynamicComponentTypeHandle A61;
        public DynamicComponentTypeHandle A62;
        public DynamicComponentTypeHandle A63;
        public ulong Mapped;

        public static DynamicComponentTypeHandle* Entry(KindHandleSet* set, int kind)
        {
            return (DynamicComponentTypeHandle*)set + kind;
        }

        public static DynamicComponentTypeHandle* Active(KindHandleSet* set, int kind)
        {
            return (DynamicComponentTypeHandle*)set + Capacity + kind;
        }

        public static bool IsMapped(KindHandleSet* set, int kind)
        {
            return (set->Mapped & (1ul << kind)) != 0;
        }

        public static void Put(ref KindHandleSet set, int kind, DynamicComponentTypeHandle entry, DynamicComponentTypeHandle active)
        {
            var pointer = (KindHandleSet*)UnsafeUtility.AddressOf(ref set);
            *Entry(pointer, kind) = entry;
            *Active(pointer, kind) = active;
            pointer->Mapped |= 1ul << kind;
        }

        public static void Update(ref KindHandleSet set, ref SystemState state, int kindCount)
        {
            var pointer = (KindHandleSet*)UnsafeUtility.AddressOf(ref set);
            for (var k = 0; k < kindCount; k++)
            {
                if (!IsMapped(pointer, k)) continue;
                Entry(pointer, k)->Update(ref state);
                Active(pointer, k)->Update(ref state);
            }
        }
    }

    internal struct KindEnableHandles
    {
        public DynamicComponentTypeHandle E0;
        public DynamicComponentTypeHandle E1;
        public DynamicComponentTypeHandle E2;
        public DynamicComponentTypeHandle E3;
        public DynamicComponentTypeHandle E4;
        public DynamicComponentTypeHandle E5;
        public DynamicComponentTypeHandle E6;
        public DynamicComponentTypeHandle E7;
        public DynamicComponentTypeHandle E8;
        public DynamicComponentTypeHandle E9;
        public DynamicComponentTypeHandle E10;
        public DynamicComponentTypeHandle E11;
        public DynamicComponentTypeHandle E12;
        public DynamicComponentTypeHandle E13;
        public DynamicComponentTypeHandle E14;
        public DynamicComponentTypeHandle E15;
        public DynamicComponentTypeHandle E16;
        public DynamicComponentTypeHandle E17;
        public DynamicComponentTypeHandle E18;
        public DynamicComponentTypeHandle E19;
        public DynamicComponentTypeHandle E20;
        public DynamicComponentTypeHandle E21;
        public DynamicComponentTypeHandle E22;
        public DynamicComponentTypeHandle E23;
        public DynamicComponentTypeHandle E24;
        public DynamicComponentTypeHandle E25;
        public DynamicComponentTypeHandle E26;
        public DynamicComponentTypeHandle E27;
        public DynamicComponentTypeHandle E28;
        public DynamicComponentTypeHandle E29;
        public DynamicComponentTypeHandle E30;
        public DynamicComponentTypeHandle E31;
        public DynamicComponentTypeHandle E32;
        public DynamicComponentTypeHandle E33;
        public DynamicComponentTypeHandle E34;
        public DynamicComponentTypeHandle E35;
        public DynamicComponentTypeHandle E36;
        public DynamicComponentTypeHandle E37;
        public DynamicComponentTypeHandle E38;
        public DynamicComponentTypeHandle E39;
        public DynamicComponentTypeHandle E40;
        public DynamicComponentTypeHandle E41;
        public DynamicComponentTypeHandle E42;
        public DynamicComponentTypeHandle E43;
        public DynamicComponentTypeHandle E44;
        public DynamicComponentTypeHandle E45;
        public DynamicComponentTypeHandle E46;
        public DynamicComponentTypeHandle E47;
        public DynamicComponentTypeHandle E48;
        public DynamicComponentTypeHandle E49;
        public DynamicComponentTypeHandle E50;
        public DynamicComponentTypeHandle E51;
        public DynamicComponentTypeHandle E52;
        public DynamicComponentTypeHandle E53;
        public DynamicComponentTypeHandle E54;
        public DynamicComponentTypeHandle E55;
        public DynamicComponentTypeHandle E56;
        public DynamicComponentTypeHandle E57;
        public DynamicComponentTypeHandle E58;
        public DynamicComponentTypeHandle E59;
        public DynamicComponentTypeHandle E60;
        public DynamicComponentTypeHandle E61;
        public DynamicComponentTypeHandle E62;
        public DynamicComponentTypeHandle E63;

        internal static ref DynamicComponentTypeHandle At(ref KindEnableHandles set, int kind)
        {
            switch (kind)
            {
                case 0: return ref set.E0;
                case 1: return ref set.E1;
                case 2: return ref set.E2;
                case 3: return ref set.E3;
                case 4: return ref set.E4;
                case 5: return ref set.E5;
                case 6: return ref set.E6;
                case 7: return ref set.E7;
                case 8: return ref set.E8;
                case 9: return ref set.E9;
                case 10: return ref set.E10;
                case 11: return ref set.E11;
                case 12: return ref set.E12;
                case 13: return ref set.E13;
                case 14: return ref set.E14;
                case 15: return ref set.E15;
                case 16: return ref set.E16;
                case 17: return ref set.E17;
                case 18: return ref set.E18;
                case 19: return ref set.E19;
                case 20: return ref set.E20;
                case 21: return ref set.E21;
                case 22: return ref set.E22;
                case 23: return ref set.E23;
                case 24: return ref set.E24;
                case 25: return ref set.E25;
                case 26: return ref set.E26;
                case 27: return ref set.E27;
                case 28: return ref set.E28;
                case 29: return ref set.E29;
                case 30: return ref set.E30;
                case 31: return ref set.E31;
                case 32: return ref set.E32;
                case 33: return ref set.E33;
                case 34: return ref set.E34;
                case 35: return ref set.E35;
                case 36: return ref set.E36;
                case 37: return ref set.E37;
                case 38: return ref set.E38;
                case 39: return ref set.E39;
                case 40: return ref set.E40;
                case 41: return ref set.E41;
                case 42: return ref set.E42;
                case 43: return ref set.E43;
                case 44: return ref set.E44;
                case 45: return ref set.E45;
                case 46: return ref set.E46;
                case 47: return ref set.E47;
                case 48: return ref set.E48;
                case 49: return ref set.E49;
                case 50: return ref set.E50;
                case 51: return ref set.E51;
                case 52: return ref set.E52;
                case 53: return ref set.E53;
                case 54: return ref set.E54;
                case 55: return ref set.E55;
                case 56: return ref set.E56;
                case 57: return ref set.E57;
                case 58: return ref set.E58;
                case 59: return ref set.E59;
                case 60: return ref set.E60;
                case 61: return ref set.E61;
                case 62: return ref set.E62;
                default: return ref set.E63;
            }
        }
    }
}
