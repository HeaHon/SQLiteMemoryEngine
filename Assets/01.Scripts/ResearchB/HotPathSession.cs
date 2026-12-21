using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using SQLiteMemoryEngine.ResearchData.Canonical;

namespace SQLiteMemoryEngine.ResearchB
{
    /// <summary>
    /// Hot-Path 런타임 세션. 생성자에서 초기 적재(HydrationMs)와 인덱스·Statement 준비(PrepareMs)를 끝내고,
    /// Execute는 실제 저장소 상태에서 연산을 실행해 결과 버퍼를 채운다. 인덱스 프로파일은 I1_Standard
    /// (기본 키 + Transform(zone_id) 보조 인덱스)로 모든 엔진에 같게 둔다.
    /// </summary>
    public abstract class HotPathSession : IDisposable
    {
        public const string IndexProfile = "I1_Standard";

        public abstract string Engine { get; }
        public abstract string Shape { get; }
        public DataComplexity Complexity { get; protected set; }
        public double HydrationMs { get; protected set; }
        public double PrepareMs { get; protected set; }

        // ---- Phase 5: 틱 단위 원자 트랜잭션과 Cold 진입점 ----
        public bool InTick { get; private set; }

        public void BeginTick()
        {
            if (InTick) throw new InvalidOperationException("틱이 이미 열려 있음");
            ((IColdStore)this).BeginUnit();
            InTick = true;
        }

        /// <summary>성공 틱: CurrentTick을 정확히 1 올리고 커밋한다.</summary>
        public void CommitTick()
        {
            if (!InTick) throw new InvalidOperationException("열린 틱 없음");
            var store = (IColdStore)this;
            try { store.AdvanceTick(); store.CommitUnit(); }
            catch { InTick = false; try { store.RollbackUnit(); } catch { } throw; }
            InTick = false;
        }

        public void RollbackTick()
        {
            if (!InTick) return;
            InTick = false;
            ((IColdStore)this).RollbackUnit();
        }

        public void ExecuteCold(in ColdCommand c, HotResult r) => ColdLogic.Run((IColdStore)this, c, r);

        public void Execute(in HotCommand c, HotWorkload w, HotResult r)
        {
            r.Clear();
            if (InTick && (c.Op == HotOp.H08 || c.Op == HotOp.H10)) throw new InvalidOperationException("H08/H10은 자체 트랜잭션을 소유하므로 열린 틱 안에서 실행할 수 없음");
            switch (c.Op)
            {
                case HotOp.H01: GetHp(c.EntityId, r); break;
                case HotOp.H02: RequirePositive(c.Amount); ApplyDamage(c.EntityId, c.Amount, r); break;
                case HotOp.H03: RequireFinite(c.X, c.Y); SetPosition(c.EntityId, c.X, c.Y, r); break;
                case HotOp.H04: GetCombatStats(c.EntityId, r); break;
                case HotOp.H05: GetMainHand(c.EntityId, r); break;
                case HotOp.H06: TickStatus(c.EntityId, c.Key, r); break;
                case HotOp.H07: TickCooldown(c.EntityId, c.Key, r); break;
                case HotOp.H08:
                    if (w == null || c.BatchStart < 0 || c.BatchStart + w.BatchSize > w.BatchIds.Length) throw new ArgumentOutOfRangeException(nameof(c), "배치 범위 밖");
                    for (int i = 0; i < w.BatchSize; i++) RequireFinite(w.BatchX[c.BatchStart + i], w.BatchY[c.BatchStart + i]);
                    MoveBatch(w.BatchIds, w.BatchX, w.BatchY, c.BatchStart, w.BatchSize, r);
                    break;
                case HotOp.H09:
                    RequireFinite(c.X, c.Y); RequireFinite(c.X2, c.Y2);
                    if (c.X > c.X2 || c.Y > c.Y2) throw new ArgumentOutOfRangeException(nameof(c), "범위 최솟값 > 최댓값");
                    QueryRange(c.Key, c.X, c.Y, c.X2, c.Y2, r);
                    break;
                case HotOp.H10: RequirePositive(c.Amount); DamageWithStatus(c.EntityId, c.Amount, c.Key, r); break;
                default: throw new ArgumentOutOfRangeException(nameof(c), $"알 수 없는 연산 {(int)c.Op}");
            }
        }

        static void RequirePositive(int amount)
        {
            if (amount <= 0) throw new ArgumentOutOfRangeException(nameof(amount), amount, "피해량은 양수여야 함");
        }

        static void RequireFinite(float x, float y)
        {
            if (!float.IsFinite(x) || !float.IsFinite(y)) throw new ArgumentOutOfRangeException(nameof(x), "좌표는 유한한 Single이어야 함");
        }

        /// <summary>H01: Status Ok/NotFound, V0 = CurrentHp.</summary>
        protected abstract void GetHp(int entityId, HotResult r);
        /// <summary>H02: HP = max(HP - amount, 0), IsAlive = HP - amount &gt; 0. V0 = 갱신 후 HP, V1 = IsAlive.</summary>
        protected abstract void ApplyDamage(int entityId, int amount, HotResult r);
        /// <summary>H03: X·Y만 갱신 (Zone·Z 보존). Transform이 없으면 NotFound.</summary>
        protected abstract void SetPosition(int entityId, float x, float y, HotResult r);
        /// <summary>H04: V0..V7 = Level, CurrentHp, MaxHp, CurrentMp, MaxMp, Attack, Defense, IsAlive.</summary>
        protected abstract void GetCombatStats(int entityId, HotResult r);
        /// <summary>H05: Ok(장착)/NotEquipped/NotFound. V0 InstanceId, V1 ItemId, V2 Durability, Items = (EffectId, EffectType, Value) × EffectId 오름차순.</summary>
        protected abstract void GetMainHand(int entityId, HotResult r);
        /// <summary>H06: Ok(감소, V0 = 남은 틱)/Expired(제거)/NotFound(없거나 다른 Entity 소유).</summary>
        protected abstract void TickStatus(int entityId, int statusInstanceId, HotResult r);
        /// <summary>H07: Ok, V0 = max(쿨다운 - 1, 0)/NotFound.</summary>
        protected abstract void TickCooldown(int entityId, int skillId, HotResult r);
        /// <summary>H08: 한 원자적 단위. Ok(V0 = 갱신 수) 또는 RolledBack(없는 Entity, 앞선 변경 복구).</summary>
        protected abstract void MoveBatch(int[] ids, float[] xs, float[] ys, int start, int count, HotResult r);
        /// <summary>H09: 같은 Zone에서 양 끝 포함 사각형. Items = EntityId 오름차순, V0 = 건수.</summary>
        protected abstract void QueryRange(int zoneId, float minX, float minY, float maxX, float maxY, HotResult r);
        /// <summary>H10: H02 + 같은 Entity 소유 상태의 H06을 한 트랜잭션에서. Ok(V0 HP, V1 IsAlive, V2 남은 틱, V3 Ok/Expired) 또는 RolledBack.</summary>
        protected abstract void DamageWithStatus(int entityId, int amount, int statusInstanceId, HotResult r);

        // ---- 측정 밖 검증 전용 ----
        public abstract bool PeekPosition(int entityId, out float x, out float y);
        public abstract bool PeekStatus(int entityId, int statusInstanceId, out int remaining);
        /// <summary>현재 세션 상태를 Canonical로 복원한다. DB 엔진은 임시 파일로 내보내 기존 Builder.Read를 재사용한다.</summary>
        public abstract CanonicalDataSet ExportState(string scratchDirectory);

        public abstract void Dispose();

        protected static double Ms(long start) => (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
    }

    // =====================================================================
    // C# Collection 기준군: Dictionary + LINQ
    // =====================================================================

    /// <summary>
    /// 기준 C# 구현. 모델별 Dictionary(기본 키)와 Zone → Transform 목록(보조 인덱스)을 쓰고, 조회·정렬은 LINQ로 한다.
    /// 원자 단위(H08·H10)는 변경 전 값을 기록해 실패 시 복구한다.
    /// </summary>
    public sealed partial class CollectionSession : HotPathSession, IColdStore
    {
        readonly DataComplexity complexity;
        readonly MasterData master;
        readonly RuntimeData runtime; // 독립 복제본 (내보내기에서 변경되지 않는 모델을 그대로 쓴다)
        readonly Dictionary<int, EntityState> entities;
        readonly Dictionary<int, TransformState> transforms;
        readonly Dictionary<int, InventoryEntry> inventory;
        readonly Dictionary<(int, SlotType), EquipmentState> equipment;
        readonly Dictionary<int, StatusInstance> statuses;
        readonly Dictionary<(int, int), SkillState> skills;
        readonly Dictionary<int, ItemDefinition> items;
        readonly Dictionary<int, EffectDefinition> effects;
        readonly ILookup<int, ItemEffectLink> linksByItem;
        readonly Dictionary<int, List<TransformState>> zones;
        readonly List<(TransformState T, float X, float Y)> undo = new List<(TransformState, float, float)>(64);

        public override string Engine => "Collection";
        public override string Shape => "Canonical";

        public CollectionSession(CanonicalDataSet source)
        {
            long t = Stopwatch.GetTimestamp();
            Complexity = complexity = source.Complexity;
            master = source.Master;
            runtime = CanonicalClone.Runtime(source.Runtime);
            HydrationMs = Ms(t);

            t = Stopwatch.GetTimestamp();
            entities = runtime.Entities.ToDictionary(e => e.EntityId);
            transforms = runtime.Transforms.ToDictionary(x => x.EntityId);
            inventory = runtime.Inventory.ToDictionary(x => x.InstanceId);
            equipment = runtime.Equipment.ToDictionary(x => (x.EntityId, x.SlotType));
            statuses = runtime.Statuses.ToDictionary(x => x.InstanceId);
            skills = runtime.Skills.ToDictionary(x => (x.EntityId, x.SkillId));
            items = master.ItemDefinitions.ToDictionary(x => x.ItemId);
            effects = master.EffectDefinitions.ToDictionary(x => x.EffectId);
            linksByItem = master.ItemEffectLinks.ToLookup(x => x.ItemId);
            zones = runtime.Transforms.GroupBy(x => x.ZoneId).ToDictionary(g => g.Key, g => g.ToList());
            InitCold();
            PrepareMs = Ms(t);
        }

        protected override void GetHp(int entityId, HotResult r)
        {
            if (!entities.TryGetValue(entityId, out var e)) return;
            r.Status = HotCode.Ok; r.V0 = e.CurrentHp;
        }

        protected override void ApplyDamage(int entityId, int amount, HotResult r)
        {
            if (!entities.TryGetValue(entityId, out var e)) return;
            if (journal != null) { int oh = e.CurrentHp; bool oa = e.IsAlive; journal.Add(() => { e.CurrentHp = oh; e.IsAlive = oa; }); }
            Damage(e, amount);
            r.Status = HotCode.Ok; r.V0 = e.CurrentHp; r.V1 = e.IsAlive ? 1 : 0;
        }

        static void Damage(EntityState e, int amount)
        {
            long left = (long)e.CurrentHp - amount;
            e.CurrentHp = left > 0 ? (int)left : 0;
            e.IsAlive = left > 0;
        }

        protected override void SetPosition(int entityId, float x, float y, HotResult r)
        {
            if (!transforms.TryGetValue(entityId, out var t)) return;
            if (journal != null) { float ox = t.PosX, oy = t.PosY; journal.Add(() => { t.PosX = ox; t.PosY = oy; }); }
            t.PosX = x; t.PosY = y;
            r.Status = HotCode.Ok;
        }

        protected override void GetCombatStats(int entityId, HotResult r)
        {
            if (!entities.TryGetValue(entityId, out var e)) return;
            r.Status = HotCode.Ok;
            r.V0 = e.Level; r.V1 = e.CurrentHp; r.V2 = e.MaxHp; r.V3 = e.CurrentMp; r.V4 = e.MaxMp; r.V5 = e.Attack; r.V6 = e.Defense; r.V7 = e.IsAlive ? 1 : 0;
        }

        protected override void GetMainHand(int entityId, HotResult r)
        {
            if (!entities.ContainsKey(entityId)) return;
            if (!equipment.TryGetValue((entityId, SlotType.MainHand), out var eq) || !inventory.TryGetValue(eq.InstanceId, out var inv) || inv.OwnerId != entityId)
            {
                r.Status = HotCode.NotEquipped;
                return;
            }
            var item = items[inv.ItemId];
            r.Status = HotCode.Ok; r.V0 = inv.InstanceId; r.V1 = item.ItemId; r.V2 = inv.Durability;
            foreach (var e in linksByItem[item.ItemId].OrderBy(l => l.EffectId).Select(l => effects[l.EffectId]))
            {
                r.Items.Add(e.EffectId); r.Items.Add((int)e.EffectType); r.Items.Add(e.Value);
            }
        }

        protected override void TickStatus(int entityId, int statusInstanceId, HotResult r)
        {
            if (!statuses.TryGetValue(statusInstanceId, out var s) || s.EntityId != entityId) return;
            Tick(s, r);
        }

        void Tick(StatusInstance s, HotResult r)
        {
            if (journal != null) { int rem = s.RemainingTicks; bool last = rem <= 1; journal.Add(() => { s.RemainingTicks = rem; if (last) statuses[s.InstanceId] = s; }); }
            if (s.RemainingTicks > 1)
            {
                s.RemainingTicks--;
                r.Status = HotCode.Ok; r.V0 = s.RemainingTicks;
            }
            else
            {
                statuses.Remove(s.InstanceId);
                r.Status = HotCode.Expired; r.V0 = 0;
            }
        }

        protected override void TickCooldown(int entityId, int skillId, HotResult r)
        {
            if (!skills.TryGetValue((entityId, skillId), out var k)) return;
            if (journal != null) { int oc = k.RemainingCooldown; journal.Add(() => k.RemainingCooldown = oc); }
            if (k.RemainingCooldown > 0) k.RemainingCooldown--;
            r.Status = HotCode.Ok; r.V0 = k.RemainingCooldown;
        }

        protected override void MoveBatch(int[] ids, float[] xs, float[] ys, int start, int count, HotResult r)
        {
            undo.Clear();
            for (int i = start; i < start + count; i++)
            {
                if (!transforms.TryGetValue(ids[i], out var t))
                {
                    for (int u = undo.Count - 1; u >= 0; u--) { undo[u].T.PosX = undo[u].X; undo[u].T.PosY = undo[u].Y; }
                    r.Status = HotCode.RolledBack;
                    return;
                }
                undo.Add((t, t.PosX, t.PosY));
                t.PosX = xs[i]; t.PosY = ys[i];
            }
            r.Status = HotCode.Ok; r.V0 = count;
        }

        protected override void QueryRange(int zoneId, float minX, float minY, float maxX, float maxY, HotResult r)
        {
            r.Status = HotCode.Ok;
            if (!zones.TryGetValue(zoneId, out var list)) return;
            foreach (var id in list.Where(t => t.PosX >= minX && t.PosX <= maxX && t.PosY >= minY && t.PosY <= maxY).OrderBy(t => t.EntityId).Select(t => t.EntityId))
                r.Items.Add(id);
            r.V0 = r.Items.Count;
        }

        protected override void DamageWithStatus(int entityId, int amount, int statusInstanceId, HotResult r)
        {
            if (!entities.TryGetValue(entityId, out var e)) { r.Status = HotCode.RolledBack; return; }
            int oldHp = e.CurrentHp; bool oldAlive = e.IsAlive;
            Damage(e, amount);
            if (!statuses.TryGetValue(statusInstanceId, out var s) || s.EntityId != entityId)
            {
                e.CurrentHp = oldHp; e.IsAlive = oldAlive;
                r.Status = HotCode.RolledBack;
                return;
            }
            Tick(s, r);
            r.V3 = r.Status; r.V2 = r.V0;
            r.Status = HotCode.Ok; r.V0 = e.CurrentHp; r.V1 = e.IsAlive ? 1 : 0;
        }

        public override bool PeekPosition(int entityId, out float x, out float y)
        {
            x = y = 0;
            if (!transforms.TryGetValue(entityId, out var t)) return false;
            x = t.PosX; y = t.PosY;
            return true;
        }

        public override bool PeekStatus(int entityId, int statusInstanceId, out int remaining)
        {
            remaining = 0;
            if (!statuses.TryGetValue(statusInstanceId, out var s) || s.EntityId != entityId) return false;
            remaining = s.RemainingTicks;
            return true;
        }

        public override CanonicalDataSet ExportState(string scratchDirectory) => ExportCold();

        public override void Dispose() { }
    }

    // =====================================================================
    // C# Optimized Collection: 직접 반복문 + 보조 인덱스 + 재사용 버퍼
    // =====================================================================

    /// <summary>
    /// 열 배열(SoA)과 ID → 슬롯 Dictionary, Zone별 EntityId 오름차순 슬롯 배열, 아이템별 효과 배열을 준비해 두고
    /// 반복문으로 처리한다. 측정 구간에서 컬렉션을 새로 만들지 않는다.
    /// </summary>
    public sealed partial class OptimizedCollectionSession : HotPathSession, IColdStore
    {
        readonly DataComplexity complexity;
        readonly MasterData master;
        readonly RuntimeData runtime; // 변경하지 않는 모델의 내보내기용 복제본

        readonly Dictionary<int, int> entitySlot;
        int[] eId, eLevel, eHp, eMaxHp, eMp, eMaxMp, eAtk, eDef, eMainHand, eBody, eDefinition, eType, tZone;
        bool[] eAlive, tHas, eLive;
        float[] tX, tY, tZ;
        int nE; // 사용 중인 Entity 슬롯 수 (삭제 슬롯 포함)
        readonly Dictionary<int, List<int>> zoneSlots; // EntityId 오름차순 슬롯 목록 (새 Id는 항상 더 크므로 끝에 추가)
        readonly Dictionary<int, int> invSlot;
        int[] invOwner, invItem, invDur, invQty;
        bool[] invLive;
        int nInv;
        readonly Dictionary<int, int[]> itemEffects; // (EffectId, EffectType, Value) × EffectId 오름차순
        readonly Dictionary<int, int> statusSlot;
        int[] sEntity, sRemain, sStatus, sStacks;
        bool[] sLive;
        int nSt;
        readonly Dictionary<long, int> skillSlot;
        int[] kCd, kEntity, kSkill;
        bool[] kLive;
        readonly int[] undoSlot;
        readonly float[] undoX, undoY;

        public override string Engine => "OptimizedCollection";
        public override string Shape => "Canonical";

        public OptimizedCollectionSession(CanonicalDataSet source)
        {
            long t = Stopwatch.GetTimestamp();
            Complexity = complexity = source.Complexity;
            master = source.Master;
            runtime = CanonicalClone.Runtime(source.Runtime);
            var r = runtime;
            int n = r.Entities.Count;
            entitySlot = new Dictionary<int, int>(n);
            eId = new int[n]; eLevel = new int[n]; eHp = new int[n]; eMaxHp = new int[n]; eMp = new int[n]; eMaxMp = new int[n];
            eAtk = new int[n]; eDef = new int[n]; eMainHand = new int[n]; eAlive = new bool[n];
            tHas = new bool[n]; tX = new float[n]; tY = new float[n];
            eBody = new int[n]; eDefinition = new int[n]; eType = new int[n]; tZone = new int[n]; tZ = new float[n]; eLive = new bool[n]; nE = n;
            for (int i = 0; i < n; i++)
            {
                var e = r.Entities[i];
                entitySlot.Add(e.EntityId, i);
                eId[i] = e.EntityId; eLevel[i] = e.Level; eHp[i] = e.CurrentHp; eMaxHp[i] = e.MaxHp; eMp[i] = e.CurrentMp; eMaxMp[i] = e.MaxMp;
                eAtk[i] = e.Attack; eDef[i] = e.Defense; eAlive[i] = e.IsAlive; eDefinition[i] = e.DefinitionId; eType[i] = (int)e.EntityType; eLive[i] = true;
            }
            foreach (var x in r.Transforms)
            {
                int s = entitySlot[x.EntityId];
                tHas[s] = true; tX[s] = x.PosX; tY[s] = x.PosY; tZ[s] = x.PosZ; tZone[s] = x.ZoneId;
            }
            int m = r.Inventory.Count;
            invSlot = new Dictionary<int, int>(m);
            invOwner = new int[m]; invItem = new int[m]; invDur = new int[m]; invQty = new int[m]; invLive = new bool[m]; nInv = m;
            for (int i = 0; i < m; i++)
            {
                var x = r.Inventory[i];
                invSlot.Add(x.InstanceId, i);
                invOwner[i] = x.OwnerId; invItem[i] = x.ItemId; invDur[i] = x.Durability; invQty[i] = x.Quantity; invLive[i] = true;
            }
            int k = r.Statuses.Count;
            statusSlot = new Dictionary<int, int>(k);
            sEntity = new int[k]; sRemain = new int[k]; sLive = new bool[k]; sStatus = new int[k]; sStacks = new int[k]; nSt = k;
            for (int i = 0; i < k; i++)
            {
                var x = r.Statuses[i];
                statusSlot.Add(x.InstanceId, i);
                sEntity[i] = x.EntityId; sRemain[i] = x.RemainingTicks; sLive[i] = true; sStatus[i] = x.StatusId; sStacks[i] = x.Stacks;
            }
            int q = r.Skills.Count;
            skillSlot = new Dictionary<long, int>(q);
            kCd = new int[q]; kEntity = new int[q]; kSkill = new int[q]; kLive = new bool[q];
            for (int i = 0; i < q; i++)
            {
                skillSlot.Add(SkillKey(r.Skills[i].EntityId, r.Skills[i].SkillId), i);
                kCd[i] = r.Skills[i].RemainingCooldown; kEntity[i] = r.Skills[i].EntityId; kSkill[i] = r.Skills[i].SkillId; kLive[i] = true;
            }
            HydrationMs = Ms(t);

            t = Stopwatch.GetTimestamp();
            foreach (var x in r.Equipment)
            {
                if (x.SlotType == SlotType.MainHand) eMainHand[entitySlot[x.EntityId]] = x.InstanceId; else eBody[entitySlot[x.EntityId]] = x.InstanceId;
                equipped.Add(x.InstanceId);
            }
            zoneSlots = r.Transforms.GroupBy(x => x.ZoneId)
                .ToDictionary(g => g.Key, g => g.OrderBy(x => x.EntityId).Select(x => entitySlot[x.EntityId]).ToList());
            var effectById = master.EffectDefinitions.ToDictionary(x => x.EffectId);
            itemEffects = master.ItemEffectLinks.GroupBy(x => x.ItemId).ToDictionary(g => g.Key,
                g => g.OrderBy(x => x.EffectId).SelectMany(x => new[] { x.EffectId, (int)effectById[x.EffectId].EffectType, effectById[x.EffectId].Value }).ToArray());
            undoSlot = new int[256]; undoX = new float[256]; undoY = new float[256];
            InitCold();
            PrepareMs = Ms(t);
        }

        static long SkillKey(int entityId, int skillId) => ((long)entityId << 32) | (uint)skillId;

        protected override void GetHp(int entityId, HotResult r)
        {
            if (!entitySlot.TryGetValue(entityId, out int s)) return;
            r.Status = HotCode.Ok; r.V0 = eHp[s];
        }

        void Damage(int s, int amount)
        {
            long left = (long)eHp[s] - amount;
            eHp[s] = left > 0 ? (int)left : 0;
            eAlive[s] = left > 0;
        }

        protected override void ApplyDamage(int entityId, int amount, HotResult r)
        {
            if (!entitySlot.TryGetValue(entityId, out int s)) return;
            if (journal != null) { int oh = eHp[s]; bool oa = eAlive[s]; journal.Add(() => { eHp[s] = oh; eAlive[s] = oa; }); }
            Damage(s, amount);
            r.Status = HotCode.Ok; r.V0 = eHp[s]; r.V1 = eAlive[s] ? 1 : 0;
        }

        protected override void SetPosition(int entityId, float x, float y, HotResult r)
        {
            if (!entitySlot.TryGetValue(entityId, out int s) || !tHas[s]) return;
            if (journal != null) { float ox = tX[s], oy = tY[s]; journal.Add(() => { tX[s] = ox; tY[s] = oy; }); }
            tX[s] = x; tY[s] = y;
            r.Status = HotCode.Ok;
        }

        protected override void GetCombatStats(int entityId, HotResult r)
        {
            if (!entitySlot.TryGetValue(entityId, out int s)) return;
            r.Status = HotCode.Ok;
            r.V0 = eLevel[s]; r.V1 = eHp[s]; r.V2 = eMaxHp[s]; r.V3 = eMp[s]; r.V4 = eMaxMp[s]; r.V5 = eAtk[s]; r.V6 = eDef[s]; r.V7 = eAlive[s] ? 1 : 0;
        }

        protected override void GetMainHand(int entityId, HotResult r)
        {
            if (!entitySlot.TryGetValue(entityId, out int s)) return;
            int inst = eMainHand[s];
            if (inst == 0 || !invSlot.TryGetValue(inst, out int i) || invOwner[i] != entityId) { r.Status = HotCode.NotEquipped; return; }
            r.Status = HotCode.Ok; r.V0 = inst; r.V1 = invItem[i]; r.V2 = invDur[i];
            if (itemEffects.TryGetValue(invItem[i], out var fx))
                for (int j = 0; j < fx.Length; j++) r.Items.Add(fx[j]);
        }

        protected override void TickStatus(int entityId, int statusInstanceId, HotResult r)
        {
            if (!statusSlot.TryGetValue(statusInstanceId, out int s) || sEntity[s] != entityId) return;
            Tick(statusInstanceId, s, r);
        }

        void Tick(int instanceId, int s, HotResult r)
        {
            if (journal != null) { int rem = sRemain[s]; journal.Add(() => { sRemain[s] = rem; if (!sLive[s]) { sLive[s] = true; statusSlot[instanceId] = s; } }); }
            if (sRemain[s] > 1)
            {
                sRemain[s]--;
                r.Status = HotCode.Ok; r.V0 = sRemain[s];
            }
            else
            {
                sLive[s] = false; sRemain[s] = 0;
                statusSlot.Remove(instanceId);
                r.Status = HotCode.Expired; r.V0 = 0;
            }
        }

        protected override void TickCooldown(int entityId, int skillId, HotResult r)
        {
            if (!skillSlot.TryGetValue(SkillKey(entityId, skillId), out int s)) return;
            if (journal != null) { int oc = kCd[s]; journal.Add(() => kCd[s] = oc); }
            if (kCd[s] > 0) kCd[s]--;
            r.Status = HotCode.Ok; r.V0 = kCd[s];
        }

        protected override void MoveBatch(int[] ids, float[] xs, float[] ys, int start, int count, HotResult r)
        {
            if (count > undoSlot.Length) throw new ArgumentOutOfRangeException(nameof(count), "배치가 복구 버퍼보다 큼");
            for (int i = 0; i < count; i++)
            {
                if (!entitySlot.TryGetValue(ids[start + i], out int s) || !tHas[s])
                {
                    for (int u = i - 1; u >= 0; u--) { tX[undoSlot[u]] = undoX[u]; tY[undoSlot[u]] = undoY[u]; }
                    r.Status = HotCode.RolledBack;
                    return;
                }
                undoSlot[i] = s; undoX[i] = tX[s]; undoY[i] = tY[s];
                tX[s] = xs[start + i]; tY[s] = ys[start + i];
            }
            r.Status = HotCode.Ok; r.V0 = count;
        }

        protected override void QueryRange(int zoneId, float minX, float minY, float maxX, float maxY, HotResult r)
        {
            r.Status = HotCode.Ok;
            if (!zoneSlots.TryGetValue(zoneId, out var slots)) return;
            for (int i = 0; i < slots.Count; i++)
            {
                int s = slots[i];
                float x = tX[s], y = tY[s];
                if (x >= minX && x <= maxX && y >= minY && y <= maxY) r.Items.Add(eId[s]);
            }
            r.V0 = r.Items.Count;
        }

        protected override void DamageWithStatus(int entityId, int amount, int statusInstanceId, HotResult r)
        {
            if (!entitySlot.TryGetValue(entityId, out int s)) { r.Status = HotCode.RolledBack; return; }
            int oldHp = eHp[s]; bool oldAlive = eAlive[s];
            Damage(s, amount);
            if (!statusSlot.TryGetValue(statusInstanceId, out int st) || sEntity[st] != entityId)
            {
                eHp[s] = oldHp; eAlive[s] = oldAlive;
                r.Status = HotCode.RolledBack;
                return;
            }
            Tick(statusInstanceId, st, r);
            r.V3 = r.Status; r.V2 = r.V0;
            r.Status = HotCode.Ok; r.V0 = eHp[s]; r.V1 = eAlive[s] ? 1 : 0;
        }

        public override bool PeekPosition(int entityId, out float x, out float y)
        {
            x = y = 0;
            if (!entitySlot.TryGetValue(entityId, out int s) || !tHas[s]) return false;
            x = tX[s]; y = tY[s];
            return true;
        }

        public override bool PeekStatus(int entityId, int statusInstanceId, out int remaining)
        {
            remaining = 0;
            if (!statusSlot.TryGetValue(statusInstanceId, out int s) || sEntity[s] != entityId) return false;
            remaining = sRemain[s];
            return true;
        }

        public override CanonicalDataSet ExportState(string scratchDirectory) => ExportCold();

        public override void Dispose() { }
    }
}
