using Unity.Entities;

namespace Tl.Unity
{
    public struct TimelineParams : IComponentData
    {
        public global::Tl.ParamRows Rows;
        public uint Stamp;

        public static TimelineParams For(in KindIndex index, global::Tl.ParamRows rows) => new TimelineParams { Rows = rows, Stamp = index.Stamp };

        public static global::Tl.ParamRows Of(EntityQuery query, in KindIndex index)
        {
            if (query.IsEmptyIgnoreFilter)
                return default;
            var found = query.GetSingleton<TimelineParams>();
            return found.Stamp == index.Stamp ? found.Rows : default;
        }
    }

    public struct TimelineParamRow : IComponentData
    {
        public int Value;

        public static ulong Binding(global::Tl.ParamRows rows, int row) => (ulong)rows.Revision(row) << 32 | (uint)(row + 1);

        public static unsafe int Of(in ArchetypeChunk chunk, ref ComponentTypeHandle<TimelineParamRow> handle, int row)
        {
            var rows = (TimelineParamRow*)chunk.GetComponentDataPtrRO(ref handle);
            return rows == null ? -1 : rows[row].Value;
        }
    }
}
