using Unity.Burst;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

namespace TlPacks.Force
{
    [BurstCompile]
    [UpdateInGroup(typeof(global::Tl.TlSimulationGroup), OrderLast = true)]
    public partial struct ForcePushSystem : ISystem
    {
        [BurstCompile]
        public void OnUpdate(ref SystemState state)
        {
            state.Dependency = new MoveByPushThenClearIt { SecondsThisTick = SystemAPI.Time.DeltaTime }.ScheduleParallel(state.Dependency);
        }
    }

    [BurstCompile]
    public partial struct MoveByPushThenClearIt : IJobEntity
    {
        public float SecondsThisTick;

        void Execute(ref LocalTransform transform, ref global::Tl.Pack.Force.Force pushThisTick)
        {
            transform.Position += new float3(pushThisTick.Value.x, pushThisTick.Value.y, pushThisTick.Value.z) * SecondsThisTick;
            pushThisTick.Value = default;
        }
    }
}
