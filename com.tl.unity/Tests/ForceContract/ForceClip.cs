using Tl;
using Unity.Mathematics;

namespace ForceContract
{
    [TlClip("Force")]
    public struct ForceClip
    {
        public float3 Direction;
        public float Strength;
        public TlCurve Falloff;
    }
}
