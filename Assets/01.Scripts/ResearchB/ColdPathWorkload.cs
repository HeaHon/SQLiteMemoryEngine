using System;
using System.Collections.Generic;
using SQLiteMemoryEngine.ResearchData.Canonical;

namespace SQLiteMemoryEngine.ResearchB
{
    /// <summary>연구 B Cold-Path 연산 (Phase 5 인계서 §2). M01은 Mixed 틱의 HP·MP 동시 갱신이다.</summary>
    public enum ColdOp { C01 = 1, C02, C03, C04, C05, C06, C07, C08, C09, C10, M01 }

    /// <summary>Cold 상태 코드. 0/1/3은 <see cref="HotCode"/>와 같은 숫자다.</summary>
    public static class ColdCode
    {
        public const int NotFound = 0, Ok = 1, RolledBack = 3, Rejected = 4, AlreadyRewarded = 5, Unsupported = 6;
    }

    /// <summary>모든 엔진이 같은 값을 읽는 Cold 입력 (결과나 변경 행은 담지 않는다).</summary>
    public struct ColdCommand
    {
        public ColdOp Op;
        public int Category;
        public int EntityId;   // 소유자/대상/파티 ID
        public int A, B, C;    // 연산별 정수 입력 (아래 표)
        public float X, Y, Z;  // C09 생성 좌표
        public int FailAfter;  // C08: 보상 k건 지급 뒤 강제 실패 (0 = 없음)
        public int Mode;       // C05 0=장착 1=해제 / C08 0=진행 1=보상만

        // C01 A=최소 Rarity, B=ItemType(0=무관)
        // C02 A=최소 Rarity, B=최대 RequiredLevel, C=ItemType(0=무관)
        // C03 A=ItemId, B=Quantity
        // C04 A=InstanceId, B=소비량
        // C05 A=SlotType, B=InstanceId
        // C06 A=StatusId, B=Stacks, C=RemainingTicks (Mode 0 추가) / Mode 1 제거: A=InstanceId
        // C07 EntityId=PartyId
        // C08 A=QuestId, B=진행 증가량
        // C09 Mode 0 생성: A=DefinitionId, B=ZoneId + X/Y/Z / Mode 1 삭제: EntityId
        // C10 (입력 없음)
        // M01 A=HP 피해량, B=MP 소비량
    }

    public static class ColdOps
    {
        /// <summary>Int64를 (lo, hi) 두 정수로 싣는다.</summary>
        public static void Put64(HotResult r, long v) { r.Items.Add((int)(v & 0xFFFFFFFF)); r.Items.Add((int)(v >> 32)); }

        public static readonly ColdOp[] All = (ColdOp[])Enum.GetValues(typeof(ColdOp));
        public static readonly ColdOp[] Standalone = { ColdOp.C01, ColdOp.C02, ColdOp.C03, ColdOp.C04, ColdOp.C05, ColdOp.C06, ColdOp.C07, ColdOp.C08, ColdOp.C09, ColdOp.C10 };

        public static DataComplexity MinComplexity(ColdOp op)
        {
            switch (op)
            {
                case ColdOp.C02: case ColdOp.C09: case ColdOp.C10: case ColdOp.M01: return DataComplexity.C1_Low;
                case ColdOp.C07: case ColdOp.C08: return DataComplexity.C3_High;
                default: return DataComplexity.C2_Mid;
            }
        }

        public static bool IsSupported(ColdOp op, DataComplexity c) => (int)c >= (int)MinComplexity(op);

        public static string Title(ColdOp op)
        {
            switch (op)
            {
                case ColdOp.C01: return "인벤토리 필터링";
                case ColdOp.C02: return "아이템 검색·정렬";
                case ColdOp.C03: return "아이템 획득";
                case ColdOp.C04: return "아이템 소비";
                case ColdOp.C05: return "장비 교체";
                case ColdOp.C06: return "상태이상 추가/제거";
                case ColdOp.C07: return "파티 집계";
                case ColdOp.C08: return "퀘스트 완료·보상";
                case ColdOp.C09: return "엔티티 생성·삭제";
                case ColdOp.C10: return "월드 집계";
                default: return "HP·MP 동시 갱신";
            }
        }
    }

    /// <summary>연산 중 저장소 실패를 흉내 내는 강제 실패 (C08 보상 중간). 소유 트랜잭션이 복구해야 한다.</summary>
    public sealed class ForcedFailureException : Exception
    {
        public ForcedFailureException(string message) : base(message) { }
    }

    /// <summary>모든 엔진이 구현하는 Cold 저장소 기본 연산. 규칙(검증·순서)은 <see cref="ColdLogic"/>이 한 번만 정의한다.</summary>
    public interface IColdStore
    {
        DataComplexity Complexity { get; }
        // ---- 트랜잭션 ----
        bool InTick { get; }
        void BeginUnit();   // 소유 트랜잭션 시작 (틱 안에서는 호출되지 않는다)
        void CommitUnit();
        void RollbackUnit();
        // ---- Master 조회 ----
        bool TryItem(int itemId, out int itemType);
        bool TryCharacter(int definitionId, out int entityType, out int hp, out int mp, out int atk, out int def);
        bool TryStatusMax(int statusId, out int maxStacks);
        bool TryQuest(int questId, out int required);
        void QuestRewards(int questId, List<int> itemQty); // (ItemId, Quantity) × ItemId 오름차순
        bool ZoneExists(int zoneId);
        // ---- Runtime 조회·변경 ----
        bool GetEntity(int entityId, out int hp, out int mp, out int maxHp, out int maxMp);
        void SetVitals(int entityId, int hp, int mp, bool alive);
        void GetWorld(out long tick, out int turn, out int nextEntity, out int nextInventory, out int nextStatus);
        void SetCounters(int nextEntity, int nextInventory, int nextStatus);
        void AdvanceTick();
        bool GetInventory(int instanceId, out int ownerId, out int itemId, out int quantity);
        void InsertInventory(int instanceId, int ownerId, int itemId, int quantity, int durability);
        void SetQuantity(int instanceId, int quantity);
        void DeleteInventory(int instanceId);
        bool IsEquipped(int instanceId);
        int GetEquipment(int entityId, int slot);            // 0 = 없음
        void SetEquipment(int entityId, int slot, int instanceId);
        void DeleteEquipment(int entityId, int slot);
        int StackSum(int entityId, int statusId);
        void InsertStatus(int instanceId, int entityId, int statusId, int stacks, int remaining);
        bool GetStatusOwner(int instanceId, out int entityId);
        void DeleteStatus(int instanceId);
        bool GetQuest(int entityId, int questId, out int progress, out int state);
        void SetQuest(int entityId, int questId, int progress, int state);
        void InsertEntity(int entityId, int definitionId, int entityType, int hp, int mp, int atk, int def, int zoneId, float x, float y, float z);
        /// <summary>관련 행을 참조 순서대로 제거하고 (Transform, Inventory, Equipment, Status, Skill, Quest, Relation, Party, Attribute, Entity) 제거 수를 out 배열에 채운다.</summary>
        bool DeleteEntityCascade(int entityId, int[] removed);
        // ---- 질의 ----
        void FilterInventory(int ownerId, int minRarity, int itemType, HotResult r); // Items = 6개씩 (Instance, Item, Qty, Dur, Rarity, Type)
        void SearchItems(int minRarity, int maxLevel, int itemType, HotResult r);    // Items = 4개씩 (Item, Rarity, Level, Price), Names = 원문 이름
        void PartyAggregate(int partyId, HotResult r);   // V0 = 멤버 수, V1 = 생존, 합계는 Items 5×(lo,hi)
        void WorldAggregate(HotResult r);                // V0 = 수, V1 = 생존, Items = HP합·MP합 (lo,hi 각 2칸), 이후 Zone별 (Zone, 수)
    }

    /// <summary>Cold 규칙. 사전 조건을 모두 검증한 뒤에만 쓰기 연산을 호출하므로 업무 거부는 무변경이다.</summary>
    public static class ColdLogic
    {
        public const int Durability = 100;

        public static void Run(IColdStore s, in ColdCommand c, HotResult r)
        {
            r.Clear();
            if (!ColdOps.IsSupported(c.Op, s.Complexity)) { r.Status = ColdCode.Unsupported; return; }
            if (s.InTick) { Dispatch(s, c, r); return; }
            s.BeginUnit();
            bool done = false;
            try
            {
                Dispatch(s, c, r);
                s.CommitUnit();
                done = true;
            }
            catch (ForcedFailureException)
            {
                s.RollbackUnit(); done = true;
                r.Clear(); r.Status = ColdCode.RolledBack;
            }
            finally
            {
                if (!done) s.RollbackUnit();
            }
        }

        static void Dispatch(IColdStore s, in ColdCommand c, HotResult r)
        {
            switch (c.Op)
            {
                case ColdOp.C01: C01(s, c, r); break;
                case ColdOp.C02: s.SearchItems(c.A, c.B, c.C, r); r.Status = ColdCode.Ok; r.V0 = r.Names.Count; break;
                case ColdOp.C03: C03(s, c, r); break;
                case ColdOp.C04: C04(s, c, r); break;
                case ColdOp.C05: C05(s, c, r); break;
                case ColdOp.C06: C06(s, c, r); break;
                case ColdOp.C07: s.PartyAggregate(c.EntityId, r); r.Status = ColdCode.Ok; break;
                case ColdOp.C08: C08(s, c, r); break;
                case ColdOp.C09: C09(s, c, r); break;
                case ColdOp.C10:
                    s.WorldAggregate(r);
                    s.GetWorld(out long tick, out int turn, out _, out _, out _);
                    r.V2 = unchecked((int)tick); r.V3 = (int)(tick >> 32); r.V4 = turn;
                    r.Status = ColdCode.Ok; break; // V2/V3 = CurrentTick low/high, V4 = CurrentTurn.
                case ColdOp.M01: M01(s, c, r); break;
                default: throw new ArgumentOutOfRangeException(nameof(c), $"알 수 없는 Cold 연산 {(int)c.Op}");
            }
        }

        static void C01(IColdStore s, in ColdCommand c, HotResult r)
        {
            if (!s.GetEntity(c.EntityId, out _, out _, out _, out _)) return;
            s.FilterInventory(c.EntityId, c.A, c.B, r);
            r.Status = ColdCode.Ok; r.V0 = r.Items.Count / 6;
        }

        /// <summary>새 InventoryEntry를 만든다 (자동 병합 없음). 호출 전에 owner·item·quantity가 검증되어 있어야 한다.</summary>
        static int Grant(IColdStore s, int ownerId, int itemId, int quantity)
        {
            s.GetWorld(out _, out _, out int ne, out int ni, out int ns);
            if (ni == int.MaxValue) throw new OverflowException("NextInventoryInstanceId overflow");
            s.InsertInventory(ni, ownerId, itemId, quantity, Durability);
            s.SetCounters(ne, ni + 1, ns);
            return ni;
        }

        static void C03(IColdStore s, in ColdCommand c, HotResult r)
        {
            if (c.B <= 0 || !s.GetEntity(c.EntityId, out _, out _, out _, out _) || !s.TryItem(c.A, out _)) { r.Status = c.B <= 0 ? ColdCode.Rejected : ColdCode.NotFound; return; }
            s.GetWorld(out _, out _, out _, out int ni, out _);
            if (ni == int.MaxValue) { r.Status = ColdCode.Rejected; return; }
            int inst = Grant(s, c.EntityId, c.A, c.B);
            r.Status = ColdCode.Ok; r.V0 = inst; r.V1 = c.B; r.V2 = inst + 1;
        }

        static void C04(IColdStore s, in ColdCommand c, HotResult r)
        {
            if (c.B <= 0) { r.Status = ColdCode.Rejected; return; }
            if (!s.GetInventory(c.A, out int owner, out int item, out int qty) || owner != c.EntityId) return;
            if (!s.TryItem(item, out int type) || type != (int)ItemType.Consumable || s.IsEquipped(c.A) || c.B > qty) { r.Status = ColdCode.Rejected; return; }
            int left = qty - c.B;
            if (left > 0) s.SetQuantity(c.A, left); else s.DeleteInventory(c.A);
            r.Status = ColdCode.Ok; r.V0 = c.A; r.V1 = left; r.V2 = left == 0 ? 1 : 0;
        }

        static void C05(IColdStore s, in ColdCommand c, HotResult r)
        {
            if (c.A != (int)SlotType.MainHand && c.A != (int)SlotType.Body) { r.Status = ColdCode.Rejected; return; }
            if (!s.GetEntity(c.EntityId, out _, out _, out _, out _)) return;
            int previous = s.GetEquipment(c.EntityId, c.A);
            if (c.Mode == 1)
            {
                if (previous == 0) { r.Status = ColdCode.Ok; r.V0 = 0; r.V1 = 0; return; }
                s.DeleteEquipment(c.EntityId, c.A);
                r.Status = ColdCode.Ok; r.V0 = previous; r.V1 = 0; return;
            }
            if (!s.GetInventory(c.B, out int owner, out int item, out _) || owner != c.EntityId) { r.Status = owner == 0 ? ColdCode.NotFound : ColdCode.Rejected; return; }
            if (!s.TryItem(item, out int type) || type != (c.A == (int)SlotType.MainHand ? (int)ItemType.Weapon : (int)ItemType.Armor)) { r.Status = ColdCode.Rejected; return; }
            if (previous == c.B) { r.Status = ColdCode.Ok; r.V0 = previous; r.V1 = c.B; return; } // 같은 슬롯·같은 Instance: 무변경
            if (s.IsEquipped(c.B)) { r.Status = ColdCode.Rejected; return; }
            s.SetEquipment(c.EntityId, c.A, c.B);
            r.Status = ColdCode.Ok; r.V0 = previous; r.V1 = c.B;
        }

        static void C06(IColdStore s, in ColdCommand c, HotResult r)
        {
            if (c.Mode == 1)
            {
                if (!s.GetStatusOwner(c.A, out int owner) || owner != c.EntityId) return;
                s.DeleteStatus(c.A);
                r.Status = ColdCode.Ok; r.V0 = c.A; r.V1 = 1; return;
            }
            if (c.B <= 0 || c.C <= 0) { r.Status = ColdCode.Rejected; return; }
            if (!s.GetEntity(c.EntityId, out _, out _, out _, out _) || !s.TryStatusMax(c.A, out int max)) return;
            if ((long)s.StackSum(c.EntityId, c.A) + c.B > max) { r.Status = ColdCode.Rejected; return; }
            s.GetWorld(out _, out _, out int ne, out int ni, out int ns);
            if (ns == int.MaxValue) { r.Status = ColdCode.Rejected; return; }
            s.InsertStatus(ns, c.EntityId, c.A, c.B, c.C);
            s.SetCounters(ne, ni, ns + 1);
            r.Status = ColdCode.Ok; r.V0 = ns; r.V1 = c.B; r.V2 = c.C; r.V3 = ns + 1;
        }

        static void C08(IColdStore s, in ColdCommand c, HotResult r)
        {
            if (c.Mode == 0 && c.B <= 0) { r.Status = ColdCode.Rejected; return; }
            if (!s.GetEntity(c.EntityId, out _, out _, out _, out _) || !s.TryQuest(c.A, out int required) || !s.GetQuest(c.EntityId, c.A, out int progress, out int state)) return;
            if (state == (int)QuestProgressState.Rewarded) { r.Status = ColdCode.AlreadyRewarded; r.V0 = progress; r.V1 = state; return; }
            var rewards = new List<int>();
            s.QuestRewards(c.A, rewards);
            if (c.Mode == 1 && state != (int)QuestProgressState.Completed) { r.Status = ColdCode.Rejected; return; }
            long next = c.Mode == 1 ? progress : Math.Min((long)progress + c.B, required);
            if (next < required)
            {
                s.SetQuest(c.EntityId, c.A, (int)next, (int)QuestProgressState.InProgress);
                r.Status = ColdCode.Ok; r.V0 = (int)next; r.V1 = (int)QuestProgressState.InProgress; return;
            }
            s.GetWorld(out _, out _, out _, out int ni, out _);
            if ((long)ni + rewards.Count / 2 > int.MaxValue) { r.Status = ColdCode.Rejected; return; }
            s.SetQuest(c.EntityId, c.A, required, (int)QuestProgressState.Completed);
            int granted = 0;
            for (int i = 0; i < rewards.Count; i += 2)
            {
                Grant(s, c.EntityId, rewards[i], rewards[i + 1]);
                if (++granted == c.FailAfter) throw new ForcedFailureException($"C08 보상 {granted}건 지급 뒤 강제 실패");
            }
            s.SetQuest(c.EntityId, c.A, required, (int)QuestProgressState.Rewarded);
            r.Status = ColdCode.Ok; r.V0 = required; r.V1 = (int)QuestProgressState.Rewarded; r.V2 = granted;
        }

        static void C09(IColdStore s, in ColdCommand c, HotResult r)
        {
            if (c.Mode == 1)
            {
                var removed = new int[10];
                if (!s.DeleteEntityCascade(c.EntityId, removed)) return;
                r.Status = ColdCode.Ok; r.V0 = c.EntityId;
                int total = 0;
                for (int i = 0; i < removed.Length; i++) { r.Items.Add(removed[i]); total += removed[i]; }
                r.V1 = total;
                return;
            }
            if (!float.IsFinite(c.X) || !float.IsFinite(c.Y) || !float.IsFinite(c.Z)) { r.Status = ColdCode.Rejected; return; }
            if (!s.ZoneExists(c.B) || !s.TryCharacter(c.A, out int type, out int hp, out int mp, out int atk, out int def)) return;
            s.GetWorld(out _, out _, out int ne, out int ni, out int ns);
            if (ne == int.MaxValue) { r.Status = ColdCode.Rejected; return; }
            s.InsertEntity(ne, c.A, type, hp, mp, atk, def, c.B, c.X, c.Y, c.Z);
            s.SetCounters(ne + 1, ni, ns);
            r.Status = ColdCode.Ok; r.V0 = ne; r.V1 = ne + 1; r.V2 = 2; // Entity + Transform
        }

        static void M01(IColdStore s, in ColdCommand c, HotResult r)
        {
            if (c.A <= 0 || c.B <= 0) throw new ArgumentOutOfRangeException(nameof(c), "피해량·소비량은 양수여야 함");
            if (!s.GetEntity(c.EntityId, out int hp, out int mp, out _, out _)) return;
            long h = Math.Max((long)hp - c.A, 0), m = Math.Max((long)mp - c.B, 0);
            if (h != hp || m != mp) s.SetVitals(c.EntityId, (int)h, (int)m, h > 0);
            r.Status = ColdCode.Ok; r.V0 = (int)h; r.V1 = (int)m; r.V2 = h > 0 ? 1 : 0;
        }
    }
}
