using System;
using System.Buffers.Binary;
using LiteDB;
using SQLiteMemoryEngine.ResearchData.Canonical;
using SQLiteMemoryEngine.ResearchData.Storage;
using SQLiteMemoryEngine.ResearchB;

namespace SQLiteMemoryEngine.ResearchB
{
    /// <summary>Phase 6 전용 WorldState 읽기/쓰기. Phase 5 경로는 이 경계를 호출하지 않는다.</summary>
    public interface IWorldStore
    {
        ulong GetRandom();
        /// <summary>WorldState 전체를 한 번에 설정한다 (C# 세션은 미커밋 저널에 기록되어 롤백된다).</summary>
        void SetWorldRaw(long tick, int turn, ulong random, int nextEntity, int nextInventory, int nextStatus);
    }

    public sealed partial class CollectionSession : IWorldStore
    {
        ulong IWorldStore.GetRandom() => world.RandomState;
        void IWorldStore.SetWorldRaw(long tick, int turn, ulong random, int ne, int ni, int ns)
        {
            var o = new WorldState(world.CurrentTick, world.CurrentTurn, world.RandomState, world.NextEntityId, world.NextInventoryInstanceId, world.NextStatusInstanceId);
            U(() => { world.CurrentTick = o.CurrentTick; world.CurrentTurn = o.CurrentTurn; world.RandomState = o.RandomState; world.NextEntityId = o.NextEntityId; world.NextInventoryInstanceId = o.NextInventoryInstanceId; world.NextStatusInstanceId = o.NextStatusInstanceId; });
            world.CurrentTick = tick; world.CurrentTurn = turn; world.RandomState = random; world.NextEntityId = ne; world.NextInventoryInstanceId = ni; world.NextStatusInstanceId = ns;
        }
    }

    public sealed partial class OptimizedCollectionSession : IWorldStore
    {
        ulong IWorldStore.GetRandom() => world.RandomState;
        void IWorldStore.SetWorldRaw(long tick, int turn, ulong random, int ne, int ni, int ns)
        {
            var o = new WorldState(world.CurrentTick, world.CurrentTurn, world.RandomState, world.NextEntityId, world.NextInventoryInstanceId, world.NextStatusInstanceId);
            U(() => { world.CurrentTick = o.CurrentTick; world.CurrentTurn = o.CurrentTurn; world.RandomState = o.RandomState; world.NextEntityId = o.NextEntityId; world.NextInventoryInstanceId = o.NextInventoryInstanceId; world.NextStatusInstanceId = o.NextStatusInstanceId; });
            world.CurrentTick = tick; world.CurrentTurn = turn; world.RandomState = random; world.NextEntityId = ne; world.NextInventoryInstanceId = ni; world.NextStatusInstanceId = ns;
        }
    }

    public abstract partial class SqliteSessionBase : IWorldStore
    {
        ulong IWorldStore.GetRandom()
        {
            var r = One("SELECT hex(random_state) AS S FROM v2_world_state WHERE id=1");
            if (r == null || r.S == null || r.S.Length != 16) throw new InvalidOperationException("random_state는 8바이트 BLOB이어야 함");
            var b = new byte[8];
            for (int i = 0; i < 8; i++) b[i] = Convert.ToByte(r.S.Substring(i * 2, 2), 16);
            return BinaryPrimitives.ReadUInt64LittleEndian(b);
        }

        void IWorldStore.SetWorldRaw(long tick, int turn, ulong random, int ne, int ni, int ns)
        {
            var b = new byte[8];
            BinaryPrimitives.WriteUInt64LittleEndian(b, random);
            if (X("UPDATE v2_world_state SET current_tick=?1, current_turn=?2, random_state=?3, next_entity_id=?4, next_inventory_instance_id=?5, next_status_instance_id=?6 WHERE id=1", tick, turn, b, ne, ni, ns) != 1)
                throw new InvalidOperationException("WorldState 설정 실패");
        }
    }

    public abstract partial class LiteDbSessionBase : IWorldStore
    {
        ulong IWorldStore.GetRandom()
        {
            var b = WorldDoc()["random_state"].AsBinary;
            if (b == null || b.Length != 8) throw new InvalidOperationException("random_state는 8바이트 Binary여야 함");
            return BinaryPrimitives.ReadUInt64LittleEndian(b);
        }

        void IWorldStore.SetWorldRaw(long tick, int turn, ulong random, int ne, int ni, int ns)
        {
            var w = WorldDoc();
            var b = new byte[8];
            BinaryPrimitives.WriteUInt64LittleEndian(b, random);
            w["current_tick"] = new BsonValue(tick); w["current_turn"] = turn; w["random_state"] = new BsonValue(b);
            w["next_entity_id"] = ne; w["next_inventory_instance_id"] = ni; w["next_status_instance_id"] = ns;
            if (!Col(DocumentMapper.WorldCollection).Update(w)) throw new InvalidOperationException("WorldState 설정 실패");
        }
    }
}

namespace SQLiteMemoryEngine.ResearchC
{
    /// <summary>C 전용 성공 턴: BeginTick → 명령 → World 진행(Turn checked +1, SplitMix64 1회) → CommitTick(Tick +1).</summary>
    public static class WorldTurn
    {
        public struct WorldInfo { public long Tick; public int Turn; public ulong Random; public int NextEntity, NextInventory, NextStatus; }

        public static WorldInfo Read(HotPathSession s)
        {
            var c = (IColdStore)s;
            c.GetWorld(out long tick, out int turn, out int ne, out int ni, out int ns);
            return new WorldInfo { Tick = tick, Turn = turn, Random = ((IWorldStore)s).GetRandom(), NextEntity = ne, NextInventory = ni, NextStatus = ns };
        }

        public static void Write(HotPathSession s, WorldInfo w) => ((IWorldStore)s).SetWorldRaw(w.Tick, w.Turn, w.Random, w.NextEntity, w.NextInventory, w.NextStatus);

        /// <summary>열린 틱 안에서 호출한다. 반환값은 이번 턴에 소비한 난수 출력.</summary>
        public static ulong Advance(HotPathSession s)
        {
            if (!s.InTick) throw new InvalidOperationException("World 진행은 열린 틱에서만 가능");
            var w = Read(s);
            var rng = new SplitMix64(w.Random);
            ulong output = rng.Next();
            w.Turn = checked(w.Turn + 1);
            w.Random = rng.State;
            Write(s, w);
            return output;
        }
    }
}
