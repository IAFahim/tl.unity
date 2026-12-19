using Unity.Entities;
using Unity.Mathematics;

namespace TlPacks.Motion
{
    public struct SpinOnTopOfRest : IComponentData
    {
        public quaternion RestRotation;
        public float LastShownYaw;
        public byte RestTaken;
    }

    [InternalBufferCapacity(2)]
    public struct TintedChildRenderer : IBufferElementData
    {
        public Entity Renderer;
    }
}
