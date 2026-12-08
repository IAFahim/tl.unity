using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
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

        public KindGameBlobs(uint tickRate = 0, uint vaultDuration = 4, int vaultStamina = 0,
            uint staminaAt = 0, bool shiftCatalog = false, float waltzSpeed = 7f, int jumpStamina = -1,
            bool omitVaultKinds = false, bool omitAllKinds = false, bool bindVaultStamina = false, int vaultMarker = 0, bool bindStompDamage = false,
            int stompDamage = 25, bool omitSecondStompClip = false)
        {
            var fixture = KindGameFixture.Load();
            Names = fixture.Names;
            TickRate = tickRate == 0 ? fixture.TickRate : tickRate;
            GameTlib = File.ReadAllBytes(Path.Combine(KindGameFixture.Folder, "game.tlib"));
            Settings = fixture.Settings;
            Settings.ChannelCount = fixture.Channels.Count;
            if (bindVaultStamina || bindStompDamage)
                Settings.Params = new[] { new LibraryParamDecl { Name = "delta", Type = ParamType.Int } };
            var assemblies = shiftCatalog
                ? new[] { KindGameFixture.Game, EarlierKind() }
                : new[] { KindGameFixture.Game };
            var catalog = LibraryBake.Kinds(assemblies, Settings.Kinds);
            for (var i = 0; i < Names.Count; i++)
                Assets.Add(AssetOf(Names[i]));
            for (var i = 0; i < Names.Count; i++)
            {
                var timeline = fixture.Timelines[i];
                TlTimelineParam[] bindings = null;
                if (Names[i] == "vault")
                {
                    timeline.Duration = vaultDuration;
                    timeline.Tracks[0].Clips[0].End = vaultDuration;
                    if (vaultMarker != 0)
                        timeline.Markers.Add(new TypedMarker { Type = typeof(KindGame.StepMarker), Tick = 0, Data = BitConverter.GetBytes(vaultMarker) });
                    if (vaultStamina != 0)
                    {
                        var track = new TypedTrack { Type = typeof(KindGame.StatTrack) };
                        track.Clips.Add(new TypedClip { Type = typeof(KindGame.StatClip), Start = staminaAt, End = staminaAt + 1, Data = BitConverter.GetBytes(vaultStamina) });
                        if (bindVaultStamina)
                            bindings = new[] { new TlTimelineParam { Name = "delta", Type = ParamType.Int, Track = (byte)timeline.Tracks.Count, ClipStart = staminaAt, Width = 4 } };
                        timeline.Tracks.Add(track);
                    }
                }
                if (Names[i] == "stomp")
                {
                    if (omitSecondStompClip)
                        timeline.Tracks[0].Clips.RemoveAt(1);
                    if (bindStompDamage)
                        bindings = new[] { new TlTimelineParam { Name = "delta", Type = ParamType.Int, Track = 0, ClipStart = 2, Width = 4 } };
                    if (stompDamage != 25)
                        BitConverter.GetBytes(stompDamage).CopyTo(timeline.Tracks[0].Clips[0].Data, 0);
                }
                if (Names[i] == "jump" && jumpStamina != -1)
                    foreach (var track in timeline.Tracks)
                        if (track.Type == typeof(KindGame.StatTrack))
                            BitConverter.GetBytes(jumpStamina).CopyTo(track.Clips[0].Data, 0);
                if (Names[i] == "waltz" && waltzSpeed != 7f)
                    BitConverter.GetBytes(waltzSpeed).CopyTo(timeline.Tracks[0].Clips[0].Data, 0);
                var next = timeline.Next == null ? Array.Empty<string>() : new[] { timeline.Next };
                var manifest = LibraryBake.Manifest(next, fixture.Channels, TickRate);
                var tlb = LibraryBake.BakeTyped(timeline, manifest);
                var nextAssets = timeline.Next == null ? Array.Empty<Hash128>() : new[] { AssetOf(timeline.Next) };
                var kinds = omitAllKinds || omitVaultKinds && Names[i] == "vault" ? null : LibraryBake.KindPayload(Names[i], tlb, catalog);
                Blobs.Add(TlTimelineBlobs.Create(Assets[i], TickRate, Names[i], tlb, kinds, nextAssets, null, bindings));
            }
        }

        static Assembly EarlierKind()
        {
            var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("EarlierKind"), AssemblyBuilderAccess.Run);
            var kind = assembly.DefineDynamicModule("Kinds").DefineType("Aardvark", TypeAttributes.Public | TypeAttributes.Sealed, typeof(ValueType));
            var attribute = typeof(TimelineKindAttribute);
            kind.SetCustomAttribute(new CustomAttributeBuilder(attribute.GetConstructor(Type.EmptyTypes), Array.Empty<object>(),
                new[] { attribute.GetProperty(nameof(TimelineKindAttribute.Mode)) }, new object[] { KindMode.Each }));
            kind.DefineMethod("Apply", MethodAttributes.Public | MethodAttributes.Static, typeof(void), new[] { typeof(int) }).GetILGenerator().Emit(OpCodes.Ret);
            kind.CreateType();
            return assembly;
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
