using System.Runtime.CompilerServices;
using Unity.Burst;
using Unity.Burst.Intrinsics;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;
using Unity.Entities.LowLevel.Unsafe;
using Unity.Jobs;

namespace Tl.Unity
{
    public static class KindCounter
    {
        public const int DroppedPulses = 0;
        public const int DroppedStarts = 1;
        public const int ManagedRuns = 2;
        public const int Count = 3;
    }

    [BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard)]
    internal unsafe struct KindRecoverDensePulsesJob : IJobChunk
    {
        [NativeDisableUnsafePtrRestriction] public KindIndex Index;
        public BufferTypeHandle<Playback> PlaybackHandle;
        [ReadOnly] public EntityTypeHandle EntityHandle;
        [NativeSetThreadIndex] internal int ThreadIndex;
        public ushort Clock;
        public int Step;
        internal ulong Lanes;
        internal bool Wrap;

        public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
        {
            var dense = Index.Dense;
            DenseSlots.Recovery(dense, Step, out var leave, out var table);
            var from = (ushort)(Clock - Step);
            var entities = chunk.GetNativeArray(EntityHandle);
            var playbacks = chunk.GetBufferAccessor(ref PlaybackHandle);
            var index = (KindIndex*)UnsafeUtility.AddressOf(ref Index);
            for (var row = 0; row < chunk.Count; row++)
            {
                var buffer = playbacks[row];
                var slots = (global::Tl.Playback*)buffer.GetUnsafePtr();
                if (DenseSlots.IsDense(slots, buffer.Length))
                    PushOwed(index, in chunk, ThreadIndex, entities[row], row, slots, buffer.Length, Clock, Step, from, leave, table, Lanes, Wrap);
            }
        }

        internal static void PushOwed(KindIndex* index, in ArchetypeChunk chunk, int threadIndex, Entity entity, int row, global::Tl.Playback* slots, int count, ushort clock, int step, ushort from, uint* leave, byte* table, ulong lanes, bool wrap)
        {
            if (DenseSlots.HasExactPulses(slots)) return;
            var dense = index->Dense;
            for (var i = 0; i < count; i++)
            {
                var slot = slots + i;
                if (slot->Timeline == 0) continue;
                var cell = DenseSlots.OwedCell(dense, slot, leave, table, from, clock, step, lanes, wrap);
                if (cell == 0) continue;
                for (var kinds = lanes; kinds != 0; kinds &= kinds - 1)
                    index->PushDensePulse((int)global::Unity.Mathematics.math.tzcnt(kinds), threadIndex, in chunk, entity, row, (int)cell - 1, slot->Timeline, (byte)i);
            }
        }
    }

    [BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard)]
    internal unsafe struct KindDenseLeaveJob : IJobChunk
    {
        [NativeDisableUnsafePtrRestriction] public DenseSpace* Space;
        public BufferTypeHandle<Playback> PlaybackHandle;
        public ComponentTypeHandle<TimelineHorizon> HorizonHandle;
        public ushort Clock;

        public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
        {
            var readOnly = chunk.GetBufferAccessorRO(ref PlaybackHandle);
            var any = false;
            for (var row = 0; row < chunk.Count && !any; row++)
            {
                var buffer = readOnly[row];
                any = DenseSlots.IsDense((global::Tl.Playback*)buffer.GetUnsafeReadOnlyPtr(), buffer.Length);
            }
            if (!any) return;
            var playbacks = chunk.GetBufferAccessor(ref PlaybackHandle);
            var horizons = chunk.Has(ref HorizonHandle) ? (byte*)chunk.GetComponentDataPtrRW(ref HorizonHandle) : null;
            for (var row = 0; row < chunk.Count; row++)
            {
                var buffer = playbacks[row];
                var slots = (global::Tl.Playback*)buffer.GetUnsafePtr();
                if (!DenseSlots.IsDense(slots, buffer.Length)) continue;
                DenseSlots.Settle(Space, slots, buffer.Length, Clock);
                if (horizons != null) horizons[row] = 0;
            }
        }
    }

    [BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard)]
    internal unsafe struct KindDenseLeaveRecoverJob : IJobChunk
    {
        [NativeDisableUnsafePtrRestriction] public KindIndex Index;
        [NativeDisableUnsafePtrRestriction] public DenseSpace* Space;
        public BufferTypeHandle<Playback> PlaybackHandle;
        public ComponentTypeHandle<TimelineHorizon> HorizonHandle;
        [ReadOnly] public EntityTypeHandle EntityHandle;
        [NativeSetThreadIndex] internal int ThreadIndex;
        public ushort Clock;
        public int Step;
        internal ulong Lanes;
        internal bool Wrap;

        public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
        {
            var readOnly = chunk.GetBufferAccessorRO(ref PlaybackHandle);
            var any = false;
            for (var row = 0; row < chunk.Count && !any; row++)
            {
                var buffer = readOnly[row];
                any = DenseSlots.IsDense((global::Tl.Playback*)buffer.GetUnsafeReadOnlyPtr(), buffer.Length);
            }
            if (!any) return;
            DenseSlots.Recovery(Index.Dense, Step, out var leave, out var table);
            var from = (ushort)(Clock - Step);
            var entities = chunk.GetNativeArray(EntityHandle);
            var playbacks = chunk.GetBufferAccessor(ref PlaybackHandle);
            var horizons = chunk.Has(ref HorizonHandle) ? (byte*)chunk.GetComponentDataPtrRW(ref HorizonHandle) : null;
            var index = (KindIndex*)UnsafeUtility.AddressOf(ref Index);
            for (var row = 0; row < chunk.Count; row++)
            {
                var buffer = playbacks[row];
                var slots = (global::Tl.Playback*)buffer.GetUnsafePtr();
                if (!DenseSlots.IsDense(slots, buffer.Length)) continue;
                KindRecoverDensePulsesJob.PushOwed(index, in chunk, ThreadIndex, entities[row], row, slots, buffer.Length, Clock, Step, from, leave, table, Lanes, Wrap);
                DenseSlots.Settle(Space, slots, buffer.Length, Clock);
                if (horizons != null) horizons[row] = 0;
            }
        }
    }

    [BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard)]
    public unsafe struct KindPulseClearJob : IJob
    {
        [NativeDisableUnsafePtrRestriction] public KindIndex Index;
        public bool AllowFastPulses;
        [ReadOnly] public BufferLookup<TimelineRequest> Requests;
        public BufferLookup<DeferredKindPulse> Deferred;
        public BufferLookup<KindEntryProvenance> Provenance;
        public int OrderVersion;
        public uint Generation;
        [ReadOnly] public EntityStorageInfoLookup Storage;
        [NativeDisableContainerSafetyRestriction] public KindHandleSet Handles;
        [ReadOnly] internal KindEnableHandles EnableHandles;
        internal ulong RecoverLanes;

        public void Execute()
        {
            if (Index.WorkerCache != null)
                for (var t = 0; t < Index.ThreadCount; t++)
                    Index.WorkerCache[t].Flags = 0;
            if (Index.TickOrderVersion != null) *Index.TickOrderVersion = OrderVersion;
            if (Index.PrevSampledCount != null && Index.SampledCount != null)
            {
                *Index.PrevSampledCount = *Index.SampledCount;
                *Index.SampledCount = 0;
            }
            ulong fast = 0;
            for (var k = 0; k < Index.KindCount; k++)
            {
                if (Index.SlowCount[k] != 0)
                {
                    Index.HeldBufferKinds[k] = 1;
                    Index.SlowCount[k] = 0;
                }
                Index.SpillCount[k] = 0;
                Index.HeldSeen[k] = 0;
                var baseLane = Index.PulseLanes + k * Index.ThreadCount;
                var anyPending = false;
                for (var t = 0; t < Index.ThreadCount; t++)
                    if (baseLane[t].Count > 0) { anyPending = true; break; }
                if (anyPending)
                {
                    FlushKind(k, baseLane);
                    Index.HeldBufferKinds[k] = 1;
                }
                if (Index.DispatchesCarriedPulses(k)) Index.DispatchPulseValues[k] = Index.NativePulseValues[k];
                if (AllowFastPulses && Index.HasPulseTable(k) && Index.HeldBufferKinds[k] == 0 &&
                    ((uint)k >= 64u || (RecoverLanes >> k & 1) == 0))
                    fast |= 1ul << k;
            }
            if (Index.TickFastPulses != null) *Index.TickFastPulses = fast;
            if (Index.Dense != null && Index.Dense->DispatchingCarriedPulses) Index.Dense->DispatchingCarriedPulses = false;
        }

        void FlushKind(int kind, KindPulseLane* baseLane)
        {
            var handleSet = (KindHandleSet*)UnsafeUtility.AddressOf(ref Handles);
            var mapped = KindHandleSet.IsMapped(handleSet, kind);
            var pv = Index.DispatchPulseValues + kind;
            var canWrite = mapped && pv->Data != null;
            if (canWrite)
            {
                var entryHandle = KindHandleSet.Entry(handleSet, kind);
                var activeHandle = KindHandleSet.Active(handleSet, kind);
                ref var enabled = ref KindEnableHandles.At(ref EnableHandles, kind);
                var starts = pv->Start;
                var carried = Index.DispatchesCarriedPulses(kind);
                var vbytes = pv->Stride;
                var stride = Index.EntryStride[kind];
                for (var th = 0; th < Index.ThreadCount; th++)
                {
                    var lane = baseLane + th;
                    var n = lane->Count;
                    if (n == 0) continue;
                    var items = lane->Items;
                    var flushing = Entity.Null;
                    var insertAt = 0;
                    for (var i = 0; i < n; i++)
                    {
                        var e = items[i].Entity;
                        if (!Storage.Exists(e)) continue;
                        var info = Storage[e];
                        if (!info.Chunk.Has(ref *entryHandle) || !info.Chunk.Has(ref *activeHandle)) continue;
                        if (!info.Chunk.Has(ref enabled) || !info.Chunk.IsComponentEnabled(ref enabled, info.IndexInChunk)) continue;
                        ref var hit = ref items[i];
                        var c = hit.Cell;
                        if (starts == null || (uint)c >= (uint)pv->Cells || hit.Timeline == 0) continue;
                        var provenance = hit.Provenance;
                        provenance.Batch = 1;
                        if (Requests.HasBuffer(e) && Requests[e].Length != 0 && Deferred.HasBuffer(e))
                        {
                            provenance.Batch = (int)Generation;
                            Deferred[e].Add(new DeferredKindPulse { Kind = (byte)kind, Slot = hit.Slot, Cell = carried ? ~c : c, Timeline = hit.Timeline, Provenance = provenance });
                            continue;
                        }
                        var s = starts[c];
                        var cnt = starts[c + 1] - s;
                        if (cnt <= 0) continue;
                        if (e != flushing)
                        {
                            flushing = e;
                            insertAt = 0;
                        }
                        var acc = info.Chunk.GetUntypedBufferAccessor(ref *entryHandle);
                        var len = acc.GetBufferLength(info.IndexInChunk);
                        acc.ResizeUninitialized(info.IndexInChunk, len + cnt);
                        var rowBase = (byte*)acc.GetUnsafePtr(info.IndexInChunk);
                        UnsafeUtility.MemMove(rowBase + (long)(insertAt + cnt) * stride, rowBase + (long)insertAt * stride, (long)(len - insertAt) * stride);
                        var sides = new KindEntrySides(Provenance[e], kind);
                        sides.Insert(insertAt, cnt);
                        var dstBase = rowBase + (long)insertAt * stride;
                        var src = pv->Data + (long)s * vbytes;
                        for (var p = 0; p < cnt; p++)
                        {
                            var dst = dstBase + (long)p * stride;
                            UnsafeUtility.MemClear(dst, stride);
                            *(global::Tl.KindEntry*)dst = new global::Tl.KindEntry { Slot = hit.Slot, Timeline = hit.Timeline,
                                Flags = global::Tl.KindEntryFlags.Pulse | global::Tl.KindEntryFlags.Ready };
                            sides.Set(insertAt + p, (global::Tl.KindEntry*)dst, Index.FiringOffset(kind), provenance);
                            UnsafeUtility.MemCpy(dst + Index.ValueOffset(kind), src + (long)p * vbytes, vbytes);
                        }
                        insertAt += cnt;
                        if (len == 0) info.Chunk.SetComponentEnabled(ref *activeHandle, info.IndexInChunk, true);
                    }
                    lane->Count = 0;
                }
            }
            else
            {
                for (var th = 0; th < Index.ThreadCount; th++) baseLane[th].Count = 0;
            }
        }
    }

    [BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard)]
    public unsafe partial struct KindTickJob : IJobChunk
    {
        [NativeDisableUnsafePtrRestriction] public KindIndex Index;
        [NativeDisableUnsafePtrRestriction] public global::Tl.KindTables Tables;
        [ReadOnly] public EntityTypeHandle EntityHandle;
        [NativeSetThreadIndex] internal int ThreadIndex;
        public BufferTypeHandle<Playback> PlaybackHandle;
        public BufferTypeHandle<PlaybackSideState> SideHandle;
        public BufferTypeHandle<PlaybackCrossing> CrossingHandle;
        public BufferTypeHandle<DeferredKindPulse> DeferredHandle;
        public BufferTypeHandle<KindEntryProvenance> ProvenanceHandle;
        public BufferTypeHandle<TimelineRequest> RequestHandle;
        public ComponentTypeHandle<TimelinePlaying> PlayingHandle;
        public ComponentTypeHandle<TimelineHorizon> HorizonHandle;
        public ComponentTypeHandle<TimelineClock> ClockHandle;
        public BufferTypeHandle<PlaybackDue> DueHandle;
        [NativeDisableContainerSafetyRestriction] public KindHandleSet Handles;
        [ReadOnly] internal KindEnableHandles EnableHandles;
        internal ulong PulseKinds;
        [NativeDisableUnsafePtrRestriction] public int* Counters;
        public int StepDir;
        public uint LastSystemVersion;
        public bool Sweep;
        public int HorizonLimit;
        public bool ForgetHorizons;
        public ushort Now;
        public uint Generation;
        [NativeDisableUnsafePtrRestriction] public KindDense* Dense;
        [NativeDisableUnsafePtrRestriction] public DenseSpace* Space;
        public ushort DenseFrom;
        public uint DenseSequence;
        public bool DenseReady;
        public bool DenseForget;
        public bool Walked;
        internal bool RecoverDense;
        internal ulong RecoverLanes;
        internal int RecoverStep;
        public ComponentTypeHandle<TimelineDenseChunk> DenseChunkHandle;
        [ReadOnly] public ComponentTypeHandle<TimelineParamRow> ParamRowHandle;
        [NativeDisableUnsafePtrRestriction] public global::Tl.ParamRows Params;
        public NativeQueue<Entity>.ParallelWriter Resets;
        public bool TrackResets;

        public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
        {
            global::Tl.KindRules.CountManagedRun(ref Counters[KindCounter.ManagedRuns]);
            var count = chunk.Count;
            var playbackChanged = Space != null && chunk.DidChange(ref PlaybackHandle, LastSystemVersion);
            var cache = Index.WorkerCache != null && (uint)ThreadIndex < (uint)Index.ThreadCount ? Index.WorkerCache + ThreadIndex : null;
            var arch = chunk.Archetype;
            bool hasClock, hasDue, hasHorizon, hasRequest;
            if (cache != null && (cache->Flags & 1) != 0 && cache->Archetype.Equals(arch))
            {
                var cf = cache->Flags;
                hasClock = (cf & 2) != 0;
                hasDue = (cf & 4) != 0;
                hasHorizon = (cf & 8) != 0;
                hasRequest = (cf & 16) != 0;
            }
            else
            {
                hasClock = chunk.Has(ref ClockHandle);
                hasDue = hasClock && chunk.Has(ref DueHandle);
                hasHorizon = chunk.Has(ref HorizonHandle);
                hasRequest = chunk.Has(ref RequestHandle);
                if (cache != null)
                {
                    cache->Archetype = arch;
                    cache->Reach = 0;
                    cache->Flags = (byte)(1 | (hasClock ? 2 : 0) | (hasDue ? 4 : 0) | (hasHorizon ? 8 : 0) | (hasRequest ? 16 : 0));
                }
            }
            byte* horizons = null;
            ushort* clocks = null;
            var dues = default(BufferAccessor<PlaybackDue>);
            if (hasClock)
            {
                if (hasDue)
                {
                    clocks = (ushort*)chunk.GetNativeArray(ref ClockHandle).GetUnsafePtr();
                    dues = chunk.GetBufferAccessor(ref DueHandle);
                }
                else
                    Unclock(in chunk, count);
            }
            if (HorizonLimit > 0 && hasHorizon)
            {
                horizons = (byte*)chunk.GetNativeArray(ref HorizonHandle).GetUnsafePtr();
                if (ForgetHorizons || chunk.DidChange(ref PlaybackHandle, LastSystemVersion))
                {
                    UnsafeUtility.MemClear(horizons, count);
                    if (clocks != null)
                    {
                        var all = chunk.GetBufferAccessor(ref PlaybackHandle);
                        for (var row = 0; row < count; row++)
                            DueNow(dues[row], all[row].Length);
                    }
                }
            }
            else if (clocks != null)
            {
                var all = chunk.GetBufferAccessor(ref PlaybackHandle);
                for (var row = 0; row < count; row++)
                {
                    if (dues[row].Length != 0) dues[row].Clear();
                    if (clocks[row] == 0) continue;
                    TimelineTicks.Decode((global::Tl.Playback*)all[row].GetUnsafePtr(), all[row].Length, clocks[row]);
                    clocks[row] = 0;
                }
                clocks = null;
            }
            var requested = hasRequest && (Sweep || chunk.DidChange(ref RequestHandle, LastSystemVersion));
            var playing = chunk.GetEnableableBits(ref PlayingHandle);
            var buffers = Index.WorkerBuffers != null && (uint)ThreadIndex < (uint)Index.ThreadCount && Index.KindCount > 0 ? Index.WorkerBuffers + ThreadIndex * Index.KindCount : null;
            var masks = Index.WorkerMasks != null && (uint)ThreadIndex < (uint)Index.ThreadCount && Index.KindCount > 0 ? Index.WorkerMasks + ThreadIndex * Index.KindCount : null;
            var tables = Tables.Timelines != null || Tables.Closure != null ? Tables : Index.Tables;
            tables.FastPulseMask = Index.TickFastPulses != null ? *Index.TickFastPulses : 0ul;
            var paramChunk = Params.Header != null && Index.ChainedKinds != 0 && chunk.Has(ref ParamRowHandle);
            var playbacks = chunk.GetBufferAccessor(ref PlaybackHandle);
            var hasDenseChunk = Space != null && clocks == null && chunk.HasChunkComponent(ref DenseChunkHandle);
            ulong requested0 = 0, requested1 = 0;
            var enableMasks = stackalloc v128[Index.KindCount];
            var ctx = new KindCursor
            {
                Index = (KindIndex*)UnsafeUtility.AddressOf(ref Index),
                Tables = &tables,
                Handles = (KindHandleSet*)UnsafeUtility.AddressOf(ref Handles),
                EnableMasks = enableMasks,
                Buffers = buffers,
                Masks = masks,
                Counters = Counters,
                PlayingHandlePtr = (ComponentTypeHandle<TimelinePlaying>*)UnsafeUtility.AddressOf(ref PlayingHandle),
                Playbacks = playbacks,
                Sides = chunk.GetBufferAccessor(ref SideHandle),
                Crossings = chunk.GetBufferAccessor(ref CrossingHandle),
                Deferred = chunk.GetBufferAccessor(ref DeferredHandle),
                Provenance = chunk.GetBufferAccessor(ref ProvenanceHandle),
                StepDir = StepDir,
                Generation = Generation,
                EntityHandle = EntityHandle,
            };
            ctx.Bind(in chunk);
            if (cache != null)
            {
                ctx.Cache = cache;
                if ((cache->Flags & 32) != 0)
                {
                    ctx.Reach = cache->Reach;
                    ctx.HasReach = true;
                }
            }
            var recovery = default(DenseRecovery);
            ulong* deferKinds = null;
            int* insertAt = null;
            if (RecoverDense)
            {
                ctx.EnsureReach();
                ctx.ReadEnablement(ref EnableHandles, ctx.Reach & PulseKinds);
                recovery = new DenseRecovery(Index.Dense, RecoverLanes & ctx.Reach, DenseFrom, RecoverStep, !Walked);
                if (recovery.IsActive)
                {
                    var insertionOffsets = stackalloc int[64];
                    insertAt = insertionOffsets;
                    var activeKinds = stackalloc ulong[count];
                    deferKinds = activeKinds;
                    UnsafeUtility.MemClear(deferKinds, (long)count * sizeof(ulong));
                    ctx.PrepareDefer(deferKinds);
                }
            }
            if (deferKinds == null) ctx.Defer();
            if (paramChunk) tables.FastPulseMask = 0;
            if (deferKinds == null && !requested && playing.ULong0 == 0 && (count <= 64 || playing.ULong1 == 0)) return;
            if (!RecoverDense) ctx.ReadEnablement(ref EnableHandles, ctx.Reach & PulseKinds);
            if (requested)
            {
                var requests = chunk.GetBufferAccessor(ref RequestHandle);
                for (var row = 0; row < count; row++)
                {
                    var queue = requests[row];
                    if (queue.Length == 0)
                    {
                        if ((Now & 63) == 0 && queue.Capacity != 0) queue.TrimExcess();
                        continue;
                    }
                    if (deferKinds != null)
                    {
                        var buffer = playbacks[row];
                        var slotsAtRequest = (global::Tl.Playback*)buffer.GetUnsafePtr();
                        var recovered = RecoverDenseRow(ref ctx, in recovery, slotsAtRequest, buffer.Length, row, ctx.Deferred.Length != 0, insertAt, null, null, 0, 0, out _);
                        ctx.DeferRow(row, deferKinds[row] | recovered);
                    }
                    if (row < 64) requested0 |= 1ul << row;
                    else requested1 |= 1ul << (row - 64);
                    if (horizons != null) horizons[row] = 0;
                    if (clocks != null) TimelineTicks.Decode((global::Tl.Playback*)playbacks[row].GetUnsafePtr(), playbacks[row].Length, clocks[row]);
                    else if (Space != null && DenseSlots.IsDense((global::Tl.Playback*)playbacks[row].GetUnsafePtr(), playbacks[row].Length))
                        DenseSlots.Settle(Space, (global::Tl.Playback*)playbacks[row].GetUnsafePtr(), playbacks[row].Length, DenseFrom);
                    var slots = new KindSlots(playbacks[row], &ctx, row);
                    BySlot((TimelineRequest*)queue.GetUnsafePtr(), queue.Length);
                    for (var r = 0; r < queue.Length; r++)
                    {
                        var request = queue[r];
                        if (request.Op == global::Tl.RequestOp.Reset)
                        {
                            if (TrackResets) Resets.Enqueue(chunk.GetNativeArray(EntityHandle)[row]);
                            ctx.Reset(row);
                        }
                        global::Tl.PlaybackRules.Apply(ref slots, Index.Timelines, Index.TimelineCount, request.Op, request.Timeline, request.At, request.InstanceKey, out var full);
                        if (full || request.Op == global::Tl.RequestOp.Start && request.Timeline > Index.TimelineCount)
                            System.Threading.Interlocked.Increment(ref Counters[KindCounter.DroppedStarts]);
                        if (request.Op == global::Tl.RequestOp.Reset)
                        {
                            playbacks[row].Clear();
                            slots = new KindSlots(playbacks[row], &ctx, row);
                        }
                    }
                    ctx.FlushDeferred(row);
                    queue.Clear();
                    if (clocks != null)
                    {
                        TimelineTicks.Encode((global::Tl.Playback*)playbacks[row].GetUnsafePtr(), playbacks[row].Length, clocks[row]);
                        DueNow(dues[row], playbacks[row].Length);
                    }
                    ctx.SetPlaying(ref PlayingHandle, row, true);
                }
                playing = chunk.GetEnableableBits(ref PlayingHandle);
            }
            var hasPlaying = playing.ULong0 != 0 || count > 64 && playing.ULong1 != 0;
            if (deferKinds != null || hasPlaying)
            {
                var reverse = global::Tl.SlotWord.WorldReverse(StepDir > 0);
                var hadSampled = Index.PrevSampledCount == null || *Index.PrevSampledCount != 0;
                var copiesRo = hadSampled ? (TimelinePlaying*)chunk.GetRequiredComponentDataPtrRO(ref PlayingHandle) : null;
                ctx.CopiesRO = copiesRo;
                ctx.HadSampled = hadSampled;
                var anyClosed = (ctx.Closed0 | ctx.Closed1) != 0;
                var sink = new UnityPulseSink { Cursor = (KindCursor*)UnsafeUtility.AddressOf(ref ctx), EntityHandle = EntityHandle, Entities = null, ThreadIndex = ThreadIndex, IsActive = true };
                var settleParamRows = hasPlaying && paramChunk && Space != null && clocks == null;
                if (settleParamRows && hasDenseChunk &&
                    (chunk.GetChunkComponentData(ref DenseChunkHandle).State & (DenseDispatch.ExactPulses | DenseDispatch.OrderValid)) != 0)
                    chunk.GetChunkComponentDataRW(ref DenseChunkHandle).State &= unchecked((byte)~(DenseDispatch.ExactPulses | DenseDispatch.OrderValid));
                if (Space != null && clocks == null && !paramChunk)
                {
                    TickDense(in chunk, in tables, ref ctx, ref sink, playbacks, playing, copiesRo, anyClosed, horizons, reverse, playbackChanged, hasDenseChunk, requested0, requested1, in recovery, deferKinds, insertAt);
                    return;
                }
                if (deferKinds != null)
                {
                    for (var row = 0; row < count; row++)
                    {
                        var requestedWord = row < 64 ? requested0 : requested1;
                        var playingWord = row < 64 ? playing.ULong0 : playing.ULong1;
                        var rowBit = 1ul << (row & 63);
                        var buffer = playbacks[row];
                        if ((requestedWord & rowBit) == 0)
                        {
                            var slots = (global::Tl.Playback*)buffer.GetUnsafePtr();
                            var recovered = RecoverDenseRow(ref ctx, in recovery, slots, buffer.Length, row, false, insertAt, null, null, 0, 0, out _);
                            ctx.DeferRow(row, deferKinds[row] | recovered);
                        }
                        if (settleParamRows) SettleParamRow(buffer, horizons, row);
                        if ((playingWord & rowBit) == 0) continue;
                        if (copiesRo != null && copiesRo[row].Copies != 0) ctx.Sampled(row, 0);
                        sink.IsActive = !anyClosed || !ctx.IsClosed(row);
                        StepExplicit(in tables, ref ctx, ref sink, buffer, dues, clocks, horizons, row, reverse);
                    }
                    return;
                }
                if (settleParamRows)
                    for (var row = 0; row < count; row++) SettleParamRow(playbacks[row], horizons, row);
                if (clocks == null && horizons == null)
                {
                    var allPlaying = count <= 64
                        ? playing.ULong0 == (count == 64 ? ~0ul : (1ul << count) - 1)
                        : playing.ULong0 == ~0ul && playing.ULong1 == (count == 128 ? ~0ul : (1ul << (count - 64)) - 1);
                    if (allPlaying)
                    {
                        if (copiesRo == null && !anyClosed)
                        {
                            for (var row = 0; row < count; row++)
                            {
                                var slots = playbacks[row];
                                if (!global::Tl.KindRules.TickEntity(in tables, (global::Tl.Playback*)slots.GetUnsafePtr(), slots.Length, ref ctx, row, StepDir, ref sink))
                                    ctx.SetPlaying(ref PlayingHandle, row, false);
                            }
                        }
                        else
                        {
                            for (var row = 0; row < count; row++)
                            {
                                if (copiesRo != null && copiesRo[row].Copies != 0) ctx.Sampled(row, 0);
                                sink.IsActive = !anyClosed || !ctx.IsClosed(row);
                                var slots = playbacks[row];
                                if (!global::Tl.KindRules.TickEntity(in tables, (global::Tl.Playback*)slots.GetUnsafePtr(), slots.Length, ref ctx, row, StepDir, ref sink))
                                    ctx.SetPlaying(ref PlayingHandle, row, false);
                            }
                        }
                    }
                    else
                    {
                        for (var kw = 0; kw < 2; kw++)
                        {
                            if (kw == 1 && count <= 64) break;
                            var kb = kw == 0 ? playing.ULong0 : playing.ULong1;
                            while (kb != 0)
                            {
                                var row = (kw << 6) + (int)global::Unity.Mathematics.math.tzcnt(kb);
                                kb &= kb - 1;
                                if (row >= count) break;
                                if (copiesRo != null && copiesRo[row].Copies != 0) ctx.Sampled(row, 0);
                                sink.IsActive = !anyClosed || !ctx.IsClosed(row);
                                var slots = playbacks[row];
                                if (!global::Tl.KindRules.TickEntity(in tables, (global::Tl.Playback*)slots.GetUnsafePtr(), slots.Length, ref ctx, row, StepDir, ref sink))
                                    ctx.SetPlaying(ref PlayingHandle, row, false);
                            }
                        }
                    }
                    return;
                }
                for (var kw = 0; kw < 2; kw++)
                {
                    if (kw == 1 && count <= 64) break;
                    var kb = kw == 0 ? playing.ULong0 : playing.ULong1;
                    while (kb != 0)
                    {
                        var row = (kw << 6) + (int)global::Unity.Mathematics.math.tzcnt(kb);
                        kb &= kb - 1;
                        if (row >= count) break;
                        if (copiesRo != null && copiesRo[row].Copies != 0) ctx.Sampled(row, 0);
                        sink.IsActive = !anyClosed || !ctx.IsClosed(row);
                        StepExplicit(in tables, ref ctx, ref sink, playbacks[row], dues, clocks, horizons, row, reverse);
                    }
                }
            }
        }
    }

    public unsafe partial struct KindTickJob
    {
        static void BySlot(TimelineRequest* items, int count)
        {
            for (var i = 1; i < count; i++)
            {
                var item = items[i];
                var j = i - 1;
                while (j >= 0 && items[j].Slot > item.Slot)
                {
                    items[j + 1] = items[j];
                    j--;
                }
                items[j + 1] = item;
            }
        }

        readonly struct DenseRecovery
        {
            internal readonly uint* Leave;
            internal readonly byte* Cells;
            internal readonly ulong Lanes;
            internal readonly ushort From;
            internal readonly int Step;
            internal readonly bool Wrap;

            internal bool IsActive => Leave != null;

            internal DenseRecovery(KindDense* dense, ulong lanes, ushort clock, int step, bool wrap)
            {
                this = default;
                if (dense == null || !dense->Ready || !wrap && lanes == 0) return;
                var half = step > 0 ? 0 : dense->Rows;
                Leave = dense->Leave + half;
                Cells = dense->Table + (long)half * dense->Stride + dense->CellLane;
                Lanes = lanes;
                From = (ushort)(clock - step);
                Step = step;
                Wrap = wrap;
            }
        }

        ulong RecoverDenseRow(ref KindCursor ctx, in DenseRecovery recovery, global::Tl.Playback* slots, int count,
            int row, bool deferred, int* insertAt, uint* leave, byte* cells, ushort from, ushort to, out bool exact)
        {
            exact = false;
            ulong cleared = 0;
            if (!DenseSlots.IsDense(slots, count) || DenseSlots.HasExactPulses(slots)) return cleared;
            for (var i = 0; i < count; i++)
            {
                var slot = slots + i;
                if (slot->Timeline == 0) continue;
                if (recovery.Wrap && DenseSlots.DueOf(slot) == DenseFrom)
                    DenseSlots.Wrap(slot, recovery.Leave, recovery.From, DenseFrom, recovery.Step);
                if (leave != null && !exact) exact = NeedsExactStep(slot, leave, from, to, cells);
                if (recovery.Lanes == 0) continue;
                var cell = *(uint*)(recovery.Cells + (long)(ushort)(slot->Tick + DenseFrom) * Index.Dense->Stride);
                if (cell == 0 || slot->Timeline > Index.TimelineCount) continue;
                RecoverDenseHit(ref ctx, in recovery, row, deferred, insertAt, ref cleared, slot, i, (int)cell - 1);
            }
            return cleared;
        }

        void RecoverDenseHit(ref KindCursor ctx, in DenseRecovery recovery, int row, bool deferred, int* insertAt,
            ref ulong cleared, global::Tl.Playback* slot, int i, int cell)
        {
            var firing = Index.PulseProvenance(cell, slot->Timeline);
            for (var kinds = recovery.Lanes; kinds != 0; kinds &= kinds - 1)
            {
                var k = (int)global::Unity.Mathematics.math.tzcnt(kinds);
                if (!ctx.IsEnabled(row, k)) continue;
                var pv = Index.PulseValuesTable + k;
                var starts = pv->Start;
                if (pv->Data == null || starts == null || (uint)cell >= (uint)pv->Cells) continue;
                var s = starts[cell];
                var cnt = starts[cell + 1] - s;
                if (cnt <= 0) continue;
                Index.HeldBufferKinds[k] = 1;
                ctx.MarkSlow(k);
                if (deferred)
                {
                    var provenance = firing;
                    provenance.Batch = (int)Generation;
                    ctx.Deferred[row].Add(new DeferredKindPulse { Kind = (byte)k, Slot = (byte)i, Cell = cell, Timeline = slot->Timeline, Provenance = provenance });
                    continue;
                }
                if ((cleared >> k & 1) == 0)
                {
                    insertAt[k] = 0;
                    cleared |= 1ul << k;
                }
                var at = insertAt[k];
                var acc = ctx.Buffer(k);
                var len = acc->GetBufferLength(row);
                acc->ResizeUninitialized(row, len + cnt);
                var stride = Index.EntryStride[k];
                var rowBase = (byte*)acc->GetUnsafePtr(row);
                UnsafeUtility.MemMove(rowBase + (long)(at + cnt) * stride, rowBase + (long)at * stride, (long)(len - at) * stride);
                var sides = ctx.SidesOf(row, k);
                sides.Insert(at, cnt);
                var dstBase = rowBase + (long)at * stride;
                var vbytes = pv->Stride;
                var src = pv->Data + (long)s * vbytes;
                var provenance1 = firing;
                provenance1.Batch = 1;
                for (var p = 0; p < cnt; p++)
                {
                    var dst = dstBase + (long)p * stride;
                    UnsafeUtility.MemClear(dst, stride);
                    *(global::Tl.KindEntry*)dst = new global::Tl.KindEntry { Slot = (byte)i, Timeline = slot->Timeline,
                        Flags = global::Tl.KindEntryFlags.Pulse | global::Tl.KindEntryFlags.Ready };
                    sides.Set(at + p, (global::Tl.KindEntry*)dst, Index.FiringOffset(k), provenance1);
                    UnsafeUtility.MemCpy(dst + Index.ValueOffset(k), src + (long)p * vbytes, vbytes);
                }
                insertAt[k] = at + cnt;
                if (len == 0) ctx.SetActive(row, k, true);
            }
        }

        void TickDense(in ArchetypeChunk chunk, in global::Tl.KindTables tables, ref KindCursor ctx, ref UnityPulseSink sink, BufferAccessor<Playback> playbacks, v128 playing, TimelinePlaying* copiesRo, bool anyClosed, byte* horizons, ulong reverse, bool playbackChanged, bool hasDenseChunk, ulong requested0, ulong requested1,
            in DenseRecovery recovery, ulong* deferKinds, int* insertAt)
        {
            var count = chunk.Count;
            var from = DenseFrom;
            var to = (ushort)(from + StepDir);
            var ready = DenseReady && Dense != null && Dense->Ready;
            var settleAll = DenseForget || !ready || playbackChanged;
            var half = StepDir > 0 || !ready ? 0 : Dense->Rows;
            var leave = ready ? Dense->Leave + half : null;
            var cells = ready && Dense->Lanes != 0 ? Dense->Table + (long)half * Dense->Stride + Dense->CellLane : null;
            ulong pending0 = 0, pending1 = 0, admitted0 = ulong.MaxValue, admitted1 = ulong.MaxValue;
            if (!settleAll)
            {
                ctx.EnsureReach();
                if ((Dense->Lanes & ~(tables.FastPulseMask & ctx.Reach)) != 0)
                    admitted0 = admitted1 = 0;
                else
                    for (var kinds = Dense->Lanes & ctx.DisabledKinds; kinds != 0; kinds &= kinds - 1)
                    {
                        var kind = (int)global::Unity.Mathematics.math.tzcnt(kinds);
                        var enabled = ctx.EnableMasks[kind];
                        admitted0 &= enabled.ULong0;
                        admitted1 &= enabled.ULong1;
                    }
                for (var kinds = ctx.Reach & ~Dense->SpanKinds; kinds != 0; kinds &= kinds - 1)
                {
                    var active = chunk.GetEnableableBits(ref *KindHandleSet.Active(ctx.Handles, (int)global::Unity.Mathematics.math.tzcnt(kinds)));
                    pending0 |= active.ULong0;
                    pending1 |= active.ULong1;
                }
            }
            ulong skip0 = 0, skip1 = 0;
            var denseInfo = hasDenseChunk ? chunk.GetChunkComponentData(ref DenseChunkHandle) : default;
            var hadExact = hasDenseChunk && (denseInfo.State & DenseDispatch.ExactPulses) != 0;
            var exactPulses = false;
            if (hasDenseChunk)
            {
                var orderValid = (denseInfo.State & DenseDispatch.OrderValid) != 0 && denseInfo.OrderVersion == chunk.GetOrderVersion();
                if (!settleAll && Walked && orderValid && (denseInfo.State & 7) == 1 && denseInfo.WalkSequence == DenseSequence)
                {
                    skip0 = denseInfo.Dense0 & admitted0 & ~pending0 & ~requested0;
                    skip1 = denseInfo.Dense1 & admitted1 & ~pending1 & ~requested1;
                }
            }
            for (var kw = 0; kw < 2; kw++)
            {
                if (kw == 1 && count <= 64) break;
                var playingWord = kw == 0 ? playing.ULong0 : playing.ULong1;
                var requestedWord = kw == 0 ? requested0 : requested1;
                var ticking = playingWord & ~(kw == 0 ? skip0 : skip1);
                var kb = deferKinds == null ? ticking : ticking | ~requestedWord;
                var pendingWord = kw == 0 ? pending0 : pending1;
                var admittedWord = kw == 0 ? admitted0 : admitted1;
                while (kb != 0)
                {
                    var bit = (int)global::Unity.Mathematics.math.tzcnt(kb);
                    kb &= kb - 1;
                    var row = (kw << 6) + bit;
                    if (row >= count) break;
                    var buffer = playbacks[row];
                    var raw = (global::Tl.Playback*)buffer.GetUnsafePtr();
                    var n = buffer.Length;
                    var pending = (pendingWord >> bit & 1) != 0;
                    var checkCells = (admittedWord >> bit & 1) == 0 ? cells : null;
                    var recoveredStep = false;
                    var recoverNeedsExact = false;
                    if (deferKinds != null && (requestedWord >> bit & 1) == 0)
                    {
                        recoveredStep = !settleAll && !pending && DenseSlots.IsDense(raw, n) && !DenseSlots.HasExactPulses(raw);
                        var recovered = RecoverDenseRow(ref ctx, in recovery, raw, n, row, false, insertAt,
                            recoveredStep ? leave : null, checkCells, from, to, out recoverNeedsExact);
                        ctx.DeferRow(row, deferKinds[row] | recovered);
                        pending |= (recovered & ~Dense->SpanKinds) != 0;
                    }
                    if (((pending ? playingWord : ticking) >> bit & 1) == 0) continue;
                    if (copiesRo != null && copiesRo[row].Copies != 0) ctx.Sampled(row, 0);
                    sink.IsActive = !anyClosed || !ctx.IsClosed(row);
                    if (DenseSlots.IsDense(raw, n))
                    {
                        DenseSlots.TakeExactPulses(raw);
                        if (!settleAll && !pending)
                        {
                            if (recoveredStep)
                            {
                                if (!recoverNeedsExact)
                                {
                                    WrapDense(raw, n, leave, from, to);
                                    continue;
                                }
                            }
                            else if (StepDense(raw, n, leave, from, to, checkCells)) continue;
                        }
                        if (DenseSlots.IsDense(raw, n)) DenseSlots.Settle(Space, raw, n, from);
                        if (horizons != null) horizons[row] = 0;
                    }
                    else if (!settleAll && !pending && (copiesRo == null || copiesRo[row].Copies == 0) && Densify(raw, n, leave, from))
                    {
                        if (StepDense(raw, n, leave, from, to, checkCells)) continue;
                        if (horizons != null) horizons[row] = 0;
                    }
                    if (horizons != null)
                    {
                        var steps = horizons[row];
                        if (steps != 0)
                        {
                            horizons[row] = (byte)(steps - 1);
                            global::Tl.GlideKernel.RunScalar((ulong*)raw, n, reverse);
                            continue;
                        }
                    }
                    sink.QueuedKinds = 0;
                    if (!global::Tl.KindRules.TickEntity(in tables, raw, n, ref ctx, row, StepDir, ref sink))
                    {
                        ctx.SetPlaying(ref PlayingHandle, row, false);
                        continue;
                    }
                    buffer = playbacks[row];
                    raw = (global::Tl.Playback*)buffer.GetUnsafePtr();
                    n = buffer.Length;
                    var sampled = ctx.Copies != null && ctx.Copies[row].Copies != 0;
                    if (ready && (sink.QueuedKinds & (Dense->Lanes & Dense->Dispatch.OrderedLaneKinds)) == 0 && !sampled && !ctx.HasEntries(row, ~Dense->Lanes) && Densify(raw, n, leave, to, cells, ref exactPulses))
                    {
                        if (horizons != null) horizons[row] = 0;
                    }
                    else if (horizons != null)
                        horizons[row] = global::Tl.Horizon.OfKindRun(raw, n, in tables, in Index.Calm, reverse, HorizonLimit);
                }
            }
            if (hasDenseChunk && (playing.ULong0 | playing.ULong1) != 0 && exactPulses != hadExact)
            {
                ref var info = ref chunk.GetChunkComponentDataRW(ref DenseChunkHandle);
                if (exactPulses) info.State |= DenseDispatch.ExactPulses;
                else info.State &= unchecked((byte)~DenseDispatch.ExactPulses);
            }
        }

        bool Densify(global::Tl.Playback* raw, int n, uint* leave, ushort from)
        {
            var dummy = false;
            return Densify(raw, n, leave, from, null, ref dummy);
        }

        bool Densify(global::Tl.Playback* raw, int n, uint* leave, ushort from, byte* cells, ref bool chunkExactPulses)
        {
            if (n == 0 || n > KindDense.MaxSlots) return false;
            var space = Space;
            var live = false;
            var exactPulses = false;
            for (var i = 0; i < n; i++)
            {
                var s = raw + i;
                if (s->Timeline == 0)
                {
                    if (*(ulong*)s != 0) return false;
                    continue;
                }
                var t = s->Timeline - 1;
                if ((uint)t >= (uint)space->Timelines || (s->Flags & ~(global::Tl.PlaybackFlags.Reverse | global::Tl.PlaybackFlags.HasSideState)) != 0 || (s->Rate | s->Phase) != 0) return false;
                if (Dense->Eligible[t] == 0 || s->Tick >= space->Duration[t] || s->Channel != space->Channel[t]) return false;
                live = true;
            }
            if (!live) return false;
            for (var i = 0; i < n; i++)
            {
                var s = raw + i;
                if (s->Timeline == 0) continue;
                var at = space->RowOf(s->Timeline, (s->Flags & global::Tl.PlaybackFlags.Reverse) != 0, s->Tick);
                if (cells != null) exactPulses |= HasDensePulse(cells, at);
                var record = leave[at];
                s->Tick = (ushort)(at - from);
                DenseSlots.SetDue(s, (ushort)(from + StepDir * (int)(record & DenseSlots.GapMask)), DenseSlots.ExactEnd(record, s->Flags));
            }
            raw->Phase |= DenseSlots.Marker;
            if (exactPulses)
            {
                raw->Phase |= DenseSlots.ExactPulses;
                chunkExactPulses = true;
            }
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        bool HasDensePulse(byte* cells, ushort at) => *(uint*)(cells + (long)at * Dense->Stride) != 0;

        bool StepDense(global::Tl.Playback* raw, int n, uint* leave, ushort from, ushort to, byte* cells)
        {
            for (var i = 0; i < n; i++)
            {
                var s = raw + i;
                if (s->Timeline == 0) continue;
                if (NeedsExactStep(s, leave, from, to, cells))
                {
                    DenseSlots.Settle(Space, raw, n, from);
                    return false;
                }
            }
            WrapDense(raw, n, leave, from, to);
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        bool NeedsExactStep(global::Tl.Playback* slot, uint* leave, ushort from, ushort to, byte* cells)
        {
            var due = DenseSlots.DueOf(slot) == to;
            if (due && (slot->Phase & DenseSlots.ExactAtDue) != 0) return true;
            if (cells == null) return false;
            var shift = due ? leave[(ushort)(slot->Tick + from)] >> 16 : 0u;
            return HasDensePulse(cells, (ushort)(slot->Tick + to + shift));
        }

        void WrapDense(global::Tl.Playback* raw, int count, uint* leave, ushort from, ushort to)
        {
            for (var i = 0; i < count; i++)
            {
                var slot = raw + i;
                if (slot->Timeline != 0 && DenseSlots.DueOf(slot) == to) DenseSlots.Wrap(slot, leave, from, to, StepDir);
            }
        }

        void SettleParamRow(DynamicBuffer<Playback> buffer, byte* horizons, int row)
        {
            var slots = (global::Tl.Playback*)buffer.GetUnsafePtr();
            if (!DenseSlots.IsDense(slots, buffer.Length)) return;
            DenseSlots.Settle(Space, slots, buffer.Length, DenseFrom);
            if (horizons != null) horizons[row] = 0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        void StepExplicit(in global::Tl.KindTables tables, ref KindCursor ctx, ref UnityPulseSink sink,
            DynamicBuffer<Playback> slots, BufferAccessor<PlaybackDue> dues, ushort* clocks, byte* horizons, int row, ulong reverse)
        {
            if (clocks != null)
            {
                if (horizons[row] != 0)
                {
                    horizons[row]--;
                    clocks[row] = (ushort)(clocks[row] + StepDir);
                }
                else if (!TickLazy(in tables, ref ctx, slots, dues[row], ref clocks[row], ref horizons[row], row, reverse, ref sink))
                    ctx.SetPlaying(ref PlayingHandle, row, false);
                return;
            }
            if (horizons != null && horizons[row] != 0)
            {
                horizons[row]--;
                global::Tl.GlideKernel.RunScalar((ulong*)slots.GetUnsafePtr(), slots.Length, reverse);
                return;
            }
            var raw = (global::Tl.Playback*)slots.GetUnsafePtr();
            if (!global::Tl.KindRules.TickEntity(in tables, raw, slots.Length, ref ctx, row, StepDir, ref sink))
                ctx.SetPlaying(ref PlayingHandle, row, false);
            else if (horizons != null)
                horizons[row] = global::Tl.Horizon.OfKindRun(raw, slots.Length, in tables, in Index.Calm, reverse, HorizonLimit);
        }

        void Unclock(in ArchetypeChunk chunk, int count)
        {
            var clocks = (ushort*)chunk.GetComponentDataPtrRO(ref ClockHandle);
            var ticking = false;
            for (var row = 0; row < count && !ticking; row++)
                ticking = clocks[row] != 0;
            if (ticking)
            {
                clocks = (ushort*)chunk.GetNativeArray(ref ClockHandle).GetUnsafePtr();
                var all = chunk.GetBufferAccessor(ref PlaybackHandle);
                for (var row = 0; row < count; row++)
                {
                    if (clocks[row] == 0) continue;
                    TimelineTicks.Decode((global::Tl.Playback*)all[row].GetUnsafePtr(), all[row].Length, clocks[row]);
                    clocks[row] = 0;
                }
            }
        }

        void DueNow(DynamicBuffer<PlaybackDue> dues, int length)
        {
            dues.ResizeUninitialized(length);
            var d = (ushort*)dues.GetUnsafePtr();
            for (var i = 0; i < length; i++) d[i] = (ushort)(Now & TimelineTicks.Mask);
        }

        [global::Unity.Burst.CompilerServices.SkipLocalsInit]
        bool TickLazy(in global::Tl.KindTables tables, ref KindCursor ctx, DynamicBuffer<Playback> buffer, DynamicBuffer<PlaybackDue> dueBuffer, ref ushort clock, ref byte horizon, int row, ulong reverse, ref UnityPulseSink sink)
        {
            var before = clock;
            var after = (ushort)(clock + StepDir);
            clock = after;
            var n = buffer.Length;
            if (dueBuffer.Length != n) DueNow(dueBuffer, n);
            var d = (ushort*)dueBuffer.GetUnsafePtr();
            var pb = (global::Tl.Playback*)buffer.GetUnsafePtr();
            var now = (ushort)(Now & TimelineTicks.Mask);
            var hits = stackalloc byte[KindSlots.MaxSlots];
            var live = false;
            var near = TimelineTicks.MaxCalm + 1;
            var held = DueScan.Collect(d, n, now, hits, ref near, ref live);
            var rated = false;
            for (var k = 0; k < held; k++)
                rated |= pb[hits[k]].Rate != 0;
            if (rated)
            {
                TimelineTicks.Decode(pb, n, before);
                live = global::Tl.KindRules.TickEntity(in tables, pb, n, ref ctx, row, StepDir, ref sink);
                pb = (global::Tl.Playback*)buffer.GetUnsafePtr();
                for (var i = 0; i < n; i++)
                {
                    d[i] = TimelineTicks.Due(pb + i, in tables, in Index.Calm, reverse, now);
                    TimelineTicks.Encode(pb + i, after);
                }
                horizon = 0;
                return live;
            }
            for (var k = 0; k < held; k++)
            {
                var i = hits[k];
                var s = pb + i;
                TimelineTicks.Decode(s, before);
                live |= global::Tl.KindRules.TickSlot(in tables, ref ctx, row, i, s, StepDir);
                var due = TimelineTicks.Due(s, in tables, in Index.Calm, reverse, now);
                TimelineTicks.Encode(s, after);
                d[i] = due;
                if ((due & TimelineTicks.Inert) != 0) continue;
                live = true;
                var distance = (due - now) & TimelineTicks.Mask;
                if (distance < near) near = distance;
            }
            var limit = HorizonLimit < global::Tl.Horizon.Max ? HorizonLimit : global::Tl.Horizon.Max;
            horizon = (byte)(near - 1 < limit ? near - 1 : limit);
            return live;
        }
    }

    public unsafe struct KindSlots : global::Tl.IPlaybackSlots
    {
        DynamicBuffer<Playback> _buffer;
        global::Tl.Playback* _items;
        int _length;
        readonly KindCursor* _cursor;
        readonly int _row;

        public const int MaxSlots = 256;

        public KindSlots(DynamicBuffer<Playback> buffer, KindCursor* cursor, int row)
        {
            _buffer = buffer;
            _items = (global::Tl.Playback*)buffer.GetUnsafePtr();
            _length = buffer.Length;
            _cursor = cursor;
            _row = row;
        }

        public int Length
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _length;
        }

        public ref global::Tl.Playback this[int index]
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => ref _items[index];
        }

        public bool StartsPending => true;

        public bool TryAdd(in global::Tl.Playback playback)
        {
            if (_length >= MaxSlots) return false;
            var copy = playback;
            _buffer.Add(*(Playback*)&copy);
            _items = (global::Tl.Playback*)_buffer.GetUnsafePtr();
            _length++;
            return true;
        }

        public bool Admit(ushort timeline)
        {
            _cursor->EnsureReach();
            if (_cursor->Tables->Reaches(timeline, _cursor->Reach)) return true;
            System.Threading.Interlocked.Increment(ref _cursor->Counters[KindCounter.DroppedStarts]);
            return false;
        }

        public void Close(int index)
        {
            _cursor->MarkClosed(_row);
            global::Tl.KindRules.Close(in *_cursor->Tables, ref *_cursor, _row, ref _items[index], index, _cursor->StepDir);
        }

        public uint InstanceKeyOf(int slot) => _cursor->Side(_row).Read(slot).InstanceKey;
        public void SetInstanceKey(int slot, uint key)
        {
            if (key != 0 || HasSide(slot)) _cursor->Side(_row).SetKey(slot, key);
        }
        public global::Tl.MotionHistory HistoryOf(int slot) => _cursor->HistoryOf(_row, slot);
        public void SetHistory(int slot, in global::Tl.MotionHistory history)
        {
            if (HasSide(slot) || !history.Empty) _cursor->SetHistory(_row, slot, history);
        }

        bool HasSide(int slot) => (_items[slot].Flags & global::Tl.PlaybackFlags.HasSideState) != 0;
        public void Purge(int index) => _cursor->Purge(_row, (byte)index);
    }

    public unsafe struct KindCursor : global::Tl.IKindRows
    {
        public KindIndex* Index;
        public global::Tl.KindTables* Tables;
        public ArchetypeChunk Chunk;
        public KindHandleSet* Handles;
        internal v128* EnableMasks;
        internal ulong DisabledKinds;
        public UnsafeUntypedBufferAccessor* Buffers;
        public int* Counters;
        public int StepDir;
        public ulong Reach;
        public bool HasReach;
        public ulong Taken;
        public EnabledMask* Masks;
        public ulong Masked;
        public ulong SlowMarked;
        public ulong Closed0;
        public ulong Closed1;
        public bool SampledMarked;
        public ComponentTypeHandle<TimelinePlaying>* PlayingHandlePtr;
        public EnabledMask Playing;
        public bool HasPlaying;
        public BufferAccessor<Playback> Playbacks;
        public BufferAccessor<PlaybackSideState> Sides;
        public BufferAccessor<PlaybackCrossing> Crossings;
        public BufferAccessor<DeferredKindPulse> Deferred;
        public BufferAccessor<KindEntryProvenance> Provenance;
        internal bool KeepPendingPulses;

        internal PlaybackSideRows Side(int row) => new PlaybackSideRows { Buffer = Sides.Length == 0 ? default : Sides[row] };

        public uint Generation;
        void global::Tl.IKindRows.SetHistory(int row, int slot, in global::Tl.MotionHistory history) => SetHistory(row, slot, history);

        public global::Tl.MotionHistory HistoryOf(int row, int slot)
        {
            var history = Side(row).HistoryOf(slot, Generation, in Chunk, EntityHandle, row);
            var id = history.Predecessor;
            if (id == 0) return history;
            EnsureReach();
            return id <= Index->TimelineCount && Tables->Reaches(id, Reach) ? history : default;
        }
        public void SetHistory(int row, int slot, global::Tl.MotionHistory history)
        {
            var cells = (global::Tl.Playback*)Playbacks[row].GetUnsafePtr();
            Side(row).SetOwnedHistory(slot, ref cells[slot], history, Generation, in Chunk, EntityHandle, row);
        }
        public void ClearSlot(int row, int slot) => Side(row).Clear(slot);

        public KindWorkerCache* Cache;
        public bool HadSampled;

        public void Bind(in ArchetypeChunk chunk)
        {
            Chunk = chunk;
            Reach = 0;
            HasReach = false;
            Taken = 0;
            Masked = 0;
            DisabledKinds = 0;
            SlowMarked = 0;
            Closed0 = 0;
            Closed1 = 0;
            SampledMarked = false;
            HasPlaying = false;
            Copies = null;
            CopiesRO = null;
            Cache = null;
            HadSampled = true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void MarkClosed(int row)
        {
            if (row < 64) Closed0 |= 1ul << row;
            else Closed1 |= 1ul << (row - 64);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsClosed(int row) => (((row < 64 ? Closed0 : Closed1) >> (row & 63)) & 1) != 0;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void EnsureReach()
        {
            if (HasReach) return;
            HasReach = true;
            ulong r = 0;
            for (var k = 0; k < Index->KindCount; k++)
                if (KindHandleSet.IsMapped(Handles, k) && Chunk.Has(ref *KindHandleSet.Entry(Handles, k)) && Chunk.Has(ref *KindHandleSet.Active(Handles, k)))
                    r |= 1ul << k;
            Reach = r;
            if (Cache != null)
            {
                Cache->Reach = r;
                Cache->Flags |= 32;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void SetActive(int row, int kind, bool value)
        {
            if (Masks == null)
            {
                Chunk.SetComponentEnabled(ref *KindHandleSet.Active(Handles, kind), row, value);
                return;
            }
            if ((Masked & (1ul << kind)) == 0)
            {
                Masks[kind] = Chunk.GetEnabledMask(ref *KindHandleSet.Active(Handles, kind));
                Masked |= 1ul << kind;
            }
            Masks[kind][row] = value;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void SetPlaying(ref ComponentTypeHandle<TimelinePlaying> handle, int row, bool value)
        {
            if (!HasPlaying)
            {
                Playing = Chunk.GetEnabledMask(ref handle);
                HasPlaying = true;
            }
            Playing[row] = value;
        }

        internal UnsafeUntypedBufferAccessor* Buffer(int kind)
        {
            if ((Taken & (1ul << kind)) == 0)
            {
                Buffers[kind] = Chunk.GetUntypedBufferAccessor(ref *KindHandleSet.Entry(Handles, kind));
                Taken |= 1ul << kind;
            }
            return Buffers + kind;
        }

        internal void ReadEnablement(ref KindEnableHandles handles, ulong kinds)
        {
            if (kinds == 0) return;
            var count = Chunk.Count;
            var all0 = count >= 64 ? ulong.MaxValue : (1ul << count) - 1;
            var all1 = count <= 64 ? 0ul : count == 128 ? ulong.MaxValue : (1ul << (count - 64)) - 1;
            for (; kinds != 0; kinds &= kinds - 1)
            {
                var kind = (int)global::Unity.Mathematics.math.tzcnt(kinds);
                ref var handle = ref KindEnableHandles.At(ref handles, kind);
                if (!Chunk.Has(ref handle))
                {
                    Reach &= ~(1ul << kind);
                    continue;
                }
                var enabled = Chunk.GetEnableableBits(ref handle);
                if ((enabled.ULong0 & all0) == all0 && (enabled.ULong1 & all1) == all1) continue;
                EnableMasks[kind] = enabled;
                DisabledKinds |= 1ul << kind;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool IsEnabled(int row, int kind)
        {
            if ((DisabledKinds >> kind & 1) == 0) return true;
            var bits = EnableMasks[kind];
            return ((row < 64 ? bits.ULong0 : bits.ULong1) >> (row & 63) & 1) != 0;
        }

        internal bool HasEntries(int row, ulong kinds)
        {
            for (kinds &= Reach; kinds != 0; kinds &= kinds - 1)
                if (Buffer((int)global::Unity.Mathematics.math.tzcnt(kinds))->GetBufferLength(row) != 0)
                    return true;
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public global::Tl.KindEntry* Append(int row, global::Tl.LibraryFeeder* feeder, global::Tl.KindProvenance provenance)
        {
            EnsureReach();
            if ((Reach & (1ul << feeder->Kind)) == 0 || !IsEnabled(row, feeder->Kind)) return null;
            var entry = AppendEntry(row, feeder->Kind);
            if (entry == null) return null;
            var route = Index->Routes[feeder - Index->Sec.Feeders];
            entry->Feeder = (byte)route;
            entry->Owner = (byte)(route >> 8);
            KindEntrySides.SetFiring(entry, Index->FiringOffset(feeder->Kind), provenance);
            return entry;
        }

        public global::Tl.KindEntry* AppendEntry(int row, int kind)
        {
            EnsureReach();
            if ((Reach & (1ul << kind)) == 0) return null;
            var stride = Index->EntryStride[kind];
            var buffer = Buffer(kind);
            var length = buffer->GetBufferLength(row);
            buffer->ResizeUninitialized(row, length + 1);
            var entry = (byte*)buffer->GetUnsafePtr(row) + (long)length * stride;
            UnsafeUtility.MemClear(entry, stride);
            if (length == 0) SetActive(row, kind, true);
            MarkSlow(kind);
            return (global::Tl.KindEntry*)entry;
        }

        internal void MarkSlow(int kind)
        {
            if ((SlowMarked & (1ul << kind)) == 0 && Index->SlowCount != null)
            {
                System.Threading.Interlocked.Increment(ref Index->SlowCount[kind]);
                SlowMarked |= 1ul << kind;
            }
        }

        public void Purge(int row, byte slot)
        {
            if (!KeepPendingPulses && Deferred.Length != 0)
            {
                var pending = Deferred[row];
                var kept = 0;
                for (var i = 0; i < pending.Length; i++)
                    if (pending[i].Slot != slot) pending[kept++] = pending[i];
                pending.ResizeUninitialized(kept);
            }
            if (Crossings.Length != 0)
            {
                var crossings = Crossings[row];
                ushort kept = 0;
                for (var i = 0; i < crossings.Length; i++)
                    if (crossings[i].Value.Slot != slot) crossings[kept++] = crossings[i];
                if (kept != crossings.Length) Sampled(row, kept);
            }
            EnsureReach();
            for (var kind = 0; kind < Index->KindCount; kind++)
            {
                if ((Reach & (1ul << kind)) == 0) continue;
                var stride = Index->EntryStride[kind];
                var buffer = Buffer(kind);
                var length = buffer->GetBufferLength(row);
                if (length == 0) continue;
                var data = (byte*)buffer->GetUnsafePtr(row);
                var sides = SidesOf(row, kind);
                var kept = 0;
                for (var i = 0; i < length; i++)
                {
                    var e = (global::Tl.KindEntry*)(data + (long)i * stride);
                    if (e->Slot == slot && e->Timeline != 0 && !(KeepPendingPulses && IsPendingPulse(e->Flags)))
                    {
                        sides.Drop(i, e->Flags);
                        continue;
                    }
                    if (kept != i)
                    {
                        sides.Move(i, kept, e->Flags);
                        UnsafeUtility.MemCpy(data + (long)kept * stride, e, stride);
                    }
                    kept++;
                }
                if (kept == length) continue;
                buffer->ResizeUninitialized(row, kept);
                if (kept == 0) SetActive(row, kind, false);
            }
        }

        static bool IsPendingPulse(global::Tl.KindEntryFlags flags)
            => (flags & (global::Tl.KindEntryFlags.Pulse | global::Tl.KindEntryFlags.Span)) == global::Tl.KindEntryFlags.Pulse &&
                (flags & (global::Tl.KindEntryFlags.Ready | KindEntrySides.CapturedFrame)) != 0;

        internal void FlushDeferred(int row)
        {
            var pending = Deferred[row];
            for (var h = pending.Length - 1; h >= 0; h--)
            {
                var hit = pending[h];
                if ((uint)hit.Provenance.Batch != Generation || hit.Timeline == 0 ||
                    hit.Kind >= Index->KindCount || Index->PulseValuesTable == null) continue;
                EnsureReach();
                if ((Reach & (1ul << hit.Kind)) == 0 || !IsEnabled(row, hit.Kind)) continue;
                var carried = hit.Cell < 0;
                var values = (carried ? Index->CarriedPulseValues : Index->NativePulseValues) + hit.Kind;
                var cell = carried ? ~hit.Cell : hit.Cell;
                if (values->Start == null || (uint)cell >= (uint)values->Cells) continue;
                hit.Provenance.Batch = 1;
                var first = values->Start[cell];
                var count = values->Start[cell + 1] - first;
                if (count == 0) continue;
                var buffer = Buffer(hit.Kind);
                var stride = Index->EntryStride[hit.Kind];
                var old = buffer->GetBufferLength(row);
                buffer->ResizeUninitialized(row, old + count);
                var target = (byte*)buffer->GetUnsafePtr(row);
                var sides = SidesOf(row, hit.Kind);
                sides.Insert(0, count);
                UnsafeUtility.MemMove(target + (long)count * stride, target, (long)old * stride);
                for (var i = 0; i < count; i++)
                {
                    var dst = target + (long)i * stride;
                    UnsafeUtility.MemClear(dst, stride);
                    *(global::Tl.KindEntry*)dst = new global::Tl.KindEntry { Timeline = hit.Timeline, Slot = hit.Slot,
                        Flags = global::Tl.KindEntryFlags.Pulse | global::Tl.KindEntryFlags.Ready };
                    sides.Set(i, (global::Tl.KindEntry*)dst, Index->FiringOffset(hit.Kind), hit.Provenance);
                    UnsafeUtility.MemCpy(dst + Index->ValueOffset(hit.Kind), values->Data + (long)(first + i) * values->Stride, values->Stride);
                }
                if (old == 0) SetActive(row, hit.Kind, true);
                MarkSlow(hit.Kind);
            }
            pending.Clear();
        }

        internal void Reset(int row)
        {
            Deferred[row].Clear();
            if (Provenance.Length != 0) Provenance[row].Clear();
            Sampled(row, 0);
            var crossings = Crossings[row];
            crossings.Clear();
            crossings.TrimExcess();
            EnsureReach();
            for (var kinds = Reach; kinds != 0; kinds &= kinds - 1)
            {
                var kind = (int)global::Unity.Mathematics.math.tzcnt(kinds);
                Buffer(kind)->ResizeUninitialized(row, 0);
                SetActive(row, kind, false);
            }
        }

        internal void Defer() => PrepareDefer(null);

        internal void PrepareDefer(ulong* activeKinds)
        {
            EnsureReach();
            for (var kinds = Reach; kinds != 0; kinds &= kinds - 1)
            {
                var kind = (int)global::Unity.Mathematics.math.tzcnt(kinds);
                var active = Chunk.GetEnableableBits(ref *KindHandleSet.Active(Handles, kind));
                if ((active.ULong0 | active.ULong1) == 0) continue;
                var bit = 1ul << kind;
                if ((Tables->FastPulseMask & bit) != 0)
                {
                    Tables->FastPulseMask &= ~bit;
                    MarkSlow(kind);
                }
                var buffer = activeKinds == null ? Buffer(kind) : null;
                var stride = Index->EntryStride[kind];
                var firingAt = Index->FiringOffset(kind);
                for (var word = 0; word < 2; word++)
                    for (var bits = word == 0 ? active.ULong0 : active.ULong1; bits != 0; bits &= bits - 1)
                    {
                        var row = (word << 6) + (int)global::Unity.Mathematics.math.tzcnt(bits);
                        if (row >= Chunk.Count) break;
                        if (activeKinds != null) activeKinds[row] |= bit;
                        else SidesOf(row, kind).Defer((byte*)buffer->GetUnsafePtr(row), buffer->GetBufferLength(row), stride, firingAt);
                    }
            }
        }

        internal void DeferRow(int row, ulong kinds)
        {
            for (; kinds != 0; kinds &= kinds - 1)
            {
                var kind = (int)global::Unity.Mathematics.math.tzcnt(kinds);
                var buffer = Buffer(kind);
                SidesOf(row, kind).Defer((byte*)buffer->GetUnsafePtr(row), buffer->GetBufferLength(row),
                    Index->EntryStride[kind], Index->FiringOffset(kind));
            }
        }

        internal KindEntrySides SidesOf(int row, int kind) => new KindEntrySides(Provenance.Length == 0 ? default : Provenance[row], kind);

        public global::Tl.KindCrossing* ReserveCrossings(int row, ushort length)
        {
            var buffer = Crossings[row];
            buffer.ResizeUninitialized(length);
            return (global::Tl.KindCrossing*)buffer.GetUnsafePtr();
        }

        public TimelinePlaying* Copies;
        public TimelinePlaying* CopiesRO;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Sampled(int row, ushort samples)
        {
            if (Crossings.Length != 0) Crossings[row].ResizeUninitialized(samples);
            if (PlayingHandlePtr == null || samples == 0 && !HadSampled) return;
            if (samples != 0 && !SampledMarked && Index->SampledCount != null)
            {
                System.Threading.Interlocked.Increment(ref *Index->SampledCount);
                SampledMarked = true;
            }
            if (Copies == null)
            {
                if (samples == 0)
                {
                    if (CopiesRO == null) CopiesRO = (TimelinePlaying*)Chunk.GetRequiredComponentDataPtrRO(ref *PlayingHandlePtr);
                    if (CopiesRO[row].Copies == 0) return;
                }
                Copies = (TimelinePlaying*)Chunk.GetRequiredComponentDataPtrRW(ref *PlayingHandlePtr);
            }
            if (Copies[row].Copies != samples) Copies[row].Copies = samples;
        }

        internal EntityTypeHandle EntityHandle;
    }

    internal unsafe struct UnityPulseSink : global::Tl.IKindPulseSink
    {
        public KindCursor* Cursor;
        public EntityTypeHandle EntityHandle;
        public Entity* Entities;
        public int ThreadIndex;
        public bool IsActive;
        internal ulong QueuedKinds;

        public bool Active => IsActive;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Push(in global::Tl.KindTables t, int kind, int row, int cell, int slot, global::Tl.KindProvenance provenance)
        {
            Cursor->EnsureReach();
            if ((Cursor->Reach & (1ul << kind)) == 0 || !Cursor->IsEnabled(row, kind)) return false;
            if (Entities == null) Entities = (Entity*)Cursor->Chunk.GetNativeArray(EntityHandle).GetUnsafeReadOnlyPtr();
            var timeline = ((global::Tl.Playback*)Cursor->Playbacks[row].GetUnsafeReadOnlyPtr())[slot].Timeline;
            if (!Cursor->Index->PushPulse(kind, ThreadIndex, in Cursor->Chunk, Entities[row], row, cell, timeline, (byte)slot, provenance)) return false;
            QueuedKinds |= 1ul << kind;
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Rewind(in global::Tl.KindTables t, int kind, int row)
        {
            if (Entities == null) return;
            Cursor->Index->RewindPulse(kind, ThreadIndex, Entities[row]);
            QueuedKinds &= ~(1ul << kind);
        }
    }
}
