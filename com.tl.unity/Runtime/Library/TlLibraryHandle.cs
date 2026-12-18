using System.Runtime.InteropServices;
using Unity.Collections;
using Unity.Entities;

namespace Tl.Unity
{
    public struct TlLibraryHandle : IComponentData
    {
        internal GCHandle Value;

        public TlLibrary Library => (TlLibrary)Value.Target;
    }

    public struct TlLibraryIndex : IComponentData
    {
        public NativeHashMap<Hash128, ushort> Ids;
        public NativeHashMap<FixedString64Bytes, ushort> Names;

        public ushort IdOf(Hash128 asset) => Ids.TryGetValue(asset, out var id) ? id : (ushort)0;

        public ushort IdOf(in FixedString64Bytes timelineName) => Names.IsCreated && Names.TryGetValue(timelineName, out var id) ? id : (ushort)0;
    }
}
