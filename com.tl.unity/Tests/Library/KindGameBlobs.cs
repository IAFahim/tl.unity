using System;
using System.Collections.Generic;
using System.IO;
using Tl.Gen.Tlb;
using Tl.Unity.Bake.Tests;
using Unity.Entities;

namespace Tl.Unity.Library.Tests
{
    sealed class KindGameBlobs : IDisposable
    {
        public readonly List<string> Names;
        public readonly List<Hash128> Assets = new List<Hash128>();
        public readonly List<BlobAssetReference<TlTimelineBlob>> Blobs = new List<BlobAssetReference<TlTimelineBlob>>();
        public readonly byte[] GameTlib;
        public readonly uint TickRate;
        public readonly LibrarySettings Settings;

        public KindGameBlobs(uint tickRate = 0, uint vaultDuration = 4, int vaultStamina = 0)
        {
            var fixture = KindGameFixture.Load();
            Names = fixture.Names;
            TickRate = tickRate == 0 ? fixture.TickRate : tickRate;
            GameTlib = File.ReadAllBytes(Path.Combine(KindGameFixture.Folder, "game.tlib"));
            Settings = fixture.Settings;
            Settings.ChannelCount = fixture.Channels.Count;
            var catalog = LibraryBake.Kinds(new[] { KindGameFixture.Game }, Settings.Kinds);
            for (var i = 0; i < Names.Count; i++)
                Assets.Add(AssetOf(Names[i]));
            for (var i = 0; i < Names.Count; i++)
            {
                var timeline = fixture.Timelines[i];
                if (Names[i] == "vault")
                {
                    timeline.Duration = vaultDuration;
                    timeline.Tracks[0].Clips[0].End = vaultDuration;
                    if (vaultStamina != 0)
                    {
                        var track = new TypedTrack { Type = typeof(KindGame.StatTrack) };
                        track.Clips.Add(new TypedClip { Type = typeof(KindGame.StatClip), Start = 0, End = 1, Data = BitConverter.GetBytes(vaultStamina) });
                        timeline.Tracks.Add(track);
                    }
                }
                var next = timeline.Next == null ? Array.Empty<string>() : new[] { timeline.Next };
                var manifest = LibraryBake.Manifest(next, fixture.Channels, TickRate);
                var tlb = LibraryBake.BakeTyped(timeline, manifest);
                var nextAssets = timeline.Next == null ? Array.Empty<Hash128>() : new[] { AssetOf(timeline.Next) };
                Blobs.Add(TlTimelineBlobs.Create(Assets[i], TickRate, Names[i], tlb, LibraryBake.KindPayload(Names[i], tlb, catalog), nextAssets));
            }
        }

        public static Hash128 AssetOf(string name)
        {
            var hash = 2166136261u;
            foreach (var c in name)
                hash = (hash ^ c) * 16777619u;
            return new Hash128(hash, ~hash, 0x7100u, (uint)name.Length);
        }

        public void Dispose()
        {
            foreach (var blob in Blobs)
                if (blob.IsCreated)
                    blob.Dispose();
            Blobs.Clear();
        }
    }
}
