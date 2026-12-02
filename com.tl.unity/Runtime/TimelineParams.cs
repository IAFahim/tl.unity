using Unity.Entities;

namespace Tl.Unity
{
    public struct TimelineParams : IComponentData
    {
        public global::Tl.ParamRows Rows;

        public static global::Tl.ParamRows Of(EntityQuery query) =>
            query.IsEmptyIgnoreFilter ? default : query.GetSingleton<TimelineParams>().Rows;
    }

    public struct TimelineParamRow : IComponentData
    {
        public int Value;

        public static unsafe int Of(in ArchetypeChunk chunk, ref ComponentTypeHandle<TimelineParamRow> handle, int row)
        {
            var rows = (TimelineParamRow*)chunk.GetComponentDataPtrRO(ref handle);
            return rows == null ? -1 : rows[row].Value;
        }
    }
}
