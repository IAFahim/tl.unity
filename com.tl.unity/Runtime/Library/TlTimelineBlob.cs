using Unity.Entities;

namespace Tl.Unity
{
    public struct TlTimelineBlob
    {
        public Hash128 Asset;
        public Hash128 Content;
        public uint TickRate;
        public BlobArray<byte> Name;
        public BlobArray<byte> Tlb;
        public BlobArray<byte> Kinds;
        public BlobArray<Hash128> NextAssets;
        public BlobArray<uint> RefSites;
        public BlobArray<TlTimelineParam> Params;
    }

    public struct TlTimelineParam
    {
        public global::Unity.Collections.FixedString64Bytes Name;
        public global::Tl.ParamType Type;
        public byte Track;
        public byte Width;
        public ushort FieldOffset;
        public uint ClipStart;
    }
}
