using System;
using System.Security.Cryptography;
using System.Text;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;

namespace Tl.Unity
{
    public static unsafe class TlTimelineBlobs
    {
        public static BlobAssetReference<TlTimelineBlob> Create(Hash128 asset, uint tickRate, string name, byte[] timelineBytes, byte[] kinds, Hash128[] nextAssets)
        {
            return Create(asset, tickRate, name, timelineBytes, kinds, nextAssets, null);
        }

        public static BlobAssetReference<TlTimelineBlob> Create(Hash128 asset, uint tickRate, string name, byte[] timelineBytes, byte[] kinds, Hash128[] nextAssets, uint[] refSites)
        {
            return Create(asset, tickRate, name, timelineBytes, kinds, nextAssets, refSites, null);
        }

        public static BlobAssetReference<TlTimelineBlob> Create(Hash128 asset, uint tickRate, string name, byte[] timelineBytes, byte[] kinds, Hash128[] nextAssets, uint[] refSites, TlTimelineParam[] parameters)
        {
            if (string.IsNullOrEmpty(name))
                throw new ArgumentException("A timeline blob needs a name.", nameof(name));
            if (timelineBytes == null || timelineBytes.Length == 0)
                throw new ArgumentException("Timeline '" + name + "' has no TLB bytes.", nameof(timelineBytes));
            if (tickRate == 0)
                throw new ArgumentException("Timeline '" + name + "' has tick rate 0.", nameof(tickRate));
            kinds ??= Array.Empty<byte>();
            nextAssets ??= Array.Empty<Hash128>();
            refSites ??= Array.Empty<uint>();
            parameters ??= Array.Empty<TlTimelineParam>();
            var nameBytes = Encoding.UTF8.GetBytes(name);
            var builder = new BlobBuilder(Allocator.Temp);
            try
            {
                ref var root = ref builder.ConstructRoot<TlTimelineBlob>();
                root.Asset = asset;
                root.TickRate = tickRate;
                Copy(ref builder, ref root.Name, nameBytes);
                Copy(ref builder, ref root.Tlb, timelineBytes);
                Copy(ref builder, ref root.Kinds, kinds);
                var next = builder.Allocate(ref root.NextAssets, nextAssets.Length);
                for (var i = 0; i < nextAssets.Length; i++)
                    next[i] = nextAssets[i];
                var sites = builder.Allocate(ref root.RefSites, refSites.Length);
                for (var i = 0; i < refSites.Length; i++)
                    sites[i] = refSites[i];
                var chained = builder.Allocate(ref root.Params, parameters.Length);
                for (var i = 0; i < parameters.Length; i++)
                    chained[i] = parameters[i];
                root.Content = ContentOf(tickRate, nameBytes, timelineBytes, kinds, nextAssets, refSites, parameters);
                return builder.CreateBlobAssetReference<TlTimelineBlob>(Allocator.Persistent);
            }
            finally
            {
                builder.Dispose();
            }
        }

        public static string NameOf(ref TlTimelineBlob blob)
        {
            return Encoding.UTF8.GetString((byte*)blob.Name.GetUnsafePtr(), blob.Name.Length);
        }

        public static byte[] ToArray(ref BlobArray<byte> bytes)
        {
            var result = new byte[bytes.Length];
            if (result.Length > 0)
                fixed (byte* to = result)
                    UnsafeUtility.MemCpy(to, bytes.GetUnsafePtr(), result.Length);
            return result;
        }

        static void Copy(ref BlobBuilder builder, ref BlobArray<byte> target, byte[] source)
        {
            var array = builder.Allocate(ref target, source.Length);
            if (source.Length > 0)
                fixed (byte* from = source)
                    UnsafeUtility.MemCpy(array.GetUnsafePtr(), from, source.Length);
        }

        static Hash128 ContentOf(uint tickRate, byte[] name, byte[] timelineBytes, byte[] kinds, Hash128[] next, uint[] sites, TlTimelineParam[] parameters)
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            sha.AppendData(BitConverter.GetBytes(tickRate));
            Feed(sha, name);
            Feed(sha, timelineBytes);
            Feed(sha, kinds);
            foreach (var asset in next)
                Feed(sha, Encoding.ASCII.GetBytes(asset.ToString()));
            foreach (var site in sites)
                sha.AppendData(BitConverter.GetBytes(site));
            foreach (var param in parameters)
            {
                Feed(sha, Encoding.UTF8.GetBytes(param.Name.ToString()));
                sha.AppendData(new[] { (byte)param.Type, param.Track, param.Width });
                sha.AppendData(BitConverter.GetBytes(param.FieldOffset));
                sha.AppendData(BitConverter.GetBytes(param.ClipStart));
            }
            var digest = sha.GetHashAndReset();
            return new Hash128(BitConverter.ToUInt32(digest, 0), BitConverter.ToUInt32(digest, 4), BitConverter.ToUInt32(digest, 8), BitConverter.ToUInt32(digest, 12));
        }

        static void Feed(IncrementalHash sha, byte[] bytes)
        {
            sha.AppendData(BitConverter.GetBytes(bytes.Length));
            sha.AppendData(bytes);
        }
    }
}
