# SQLiteMemoryEngine — 연구 데이터 재설계 및 구현 명세서

## 문서 정보

| 항목 | 내용 |
| - | - |
| 프로젝트 | SQLiteMemoryEngine |
| 문서 목적 | 연구용 데이터 모델 재설계 및 구현 기준 정의 |
| 데이터 스키마 버전 | V2 |
| 연구 우선순위 | B → C → A |
| 주요 개발 환경 | Unity / C# |
| 문서 상태 | Phase 0~3.6 구현·검증 완료. Phase 3.7은 Seed 42 데이터셋 133/144개 발행·재개방 검증 통과, 전수 검증 미완료. Phase 4 Hot-Path 및 Phase 5 Cold/Mixed 구현과 S100·S1K 집중 회귀 검증 통과. Phase 6 미커밋 및 이력 복구·저장 구현과 S100·S1K 대표 정합성 검증 통과, 전체 행렬 및 성능 측정 미완료. Phase 8에 Standalone 게임 실험 환경 및 A·B·C 통합 벤치마크·연구 결과 내보내기를 구현하고 Smoke·Quick(S100·S1K) 및 후속 V1/V2 집중 회귀 검증 완료(Phase 8 구현·검증 기록 참조), 대규모 측정·시각 검수·직접 플레이 검토 미완료 |
| 검증 환경 | Unity 6000.3.14f1 Editor 배치 |
| 주요 사용 대상 | 개발자, Codex, Claude Code |

---

## 목차

1. 연구 목적

2. 연구 우선순위

3. 기존 데이터 구조의 문제점

4. 데이터 설계 기본 원칙

5. 공통 데이터 아키텍처

6. Master Data 모델

7. Runtime Data 모델

8. 데이터 복잡도 정의

9. 데이터 저장 형태 정의

10. 데이터 규모 및 생성 규칙

11. 데이터 분포 및 접근 패턴

12. 연구 B안 구현 명세

13. 연구 C안 구현 명세

14. 연구 A안 구현 명세

15. 공통 벤치마크 정책

16. 데이터 정합성 검증

17. 데이터셋 명명 및 저장 규칙

18. 프로젝트 구조

19. 단계별 구현 계획

20. 구현 완료 조건

21. AI 개발 에이전트 작업 지침

---

# 1. 연구 목적

본 프로젝트는 인메모리 데이터베이스를 활용한 게임 데이터 관리 아키텍처의 실용성, 성능 및 안정성을 검증하기 위한 연구 프로젝트이다.

기존 게임 클라이언트에서는 일반적으로 C# 객체 및 컬렉션을 사용하여 게임 런타임 상태를 관리한다.

본 연구에서는 이러한 관리 방식을 인메모리 데이터베이스로 대체하거나 보완할 수 있는지 검증한다.

주요 연구 대상은 다음과 같다.

- 게임 런타임 데이터의 직접적인 DB 관리

- 실시간 읽기 및 쓰기 연산 성능

- Hot-Path 및 Cold-Path 처리 성능

- 관리 힙 메모리 할당 및 GC 안정성

- 복합 게임 상태 변경의 원자성

- 게임 상태 저장 및 복구

- 다중 턴 Undo/Redo

- Master Data 로드 및 조회 성능

- 데이터 저장 구조에 따른 성능 차이

본 연구는 특정 데이터베이스가 우수하다는 결론을 전제로 하지 않는다.

실험 결과를 바탕으로 DB 단독 관리, 기존 컬렉션 관리, 하이브리드 관리 방식의 적용 가능성을 판단한다.

# 2. 연구 우선순위

## 2.1 연구안 정의

| 우선순위 | 연구안 | 연구 주제 | 중요도 |
| -: | - | - | - |
| 1 | B안 | In-Memory DB 기반 런타임 상태 관리 | P0 |
| 2 | C안 | 게임 상태 저장 및 롤백 | P1 |
| 3 | A안 | Master Data 로드 및 조회 | P2 |

## 2.2 연구별 핵심 질문

### 연구 B안

기존 C# 객체 및 컬렉션 대신 인메모리 DB를 게임 상태의 원본 저장소로 사용할 수 있는가?

### 연구 C안

DB 기반 상태 관리 방식이 게임 상태 저장, 복구 및 Undo/Redo에 효과적인가?

### 연구 A안

동일한 데이터 관리 아키텍처가 읽기 전용 Master Data 관리에도 효율적인가?

## 2.3 개발 범위 정책

공통 데이터셋의 필수 Format × Shape 여섯 조합을 구현하고, Phase 3.7에서 Seed 42 기준 144개 데이터셋의 실제 생성·재개방 검증을 마친다. 이후 연구 기능은 B → C → A 순서로 진행한다.

C안은 B안의 데이터 모델과 런타임 연산을 재사용한다.

A안은 기존 구현을 최대한 보존하며 신규 Master Data 모델에 연동한다.

기존 연구 A안의 기능을 제거하거나 불필요하게 재작성하지 않는다.

V2는 별도 생성·발행 경로를 사용한다. 기존 A안은 V1 모델, Shape별 생성기, 포맷 Builder, Query·Bulk Load 경로를 계속 사용한다. V1의 이름·경로와 측정 규칙은 [README.md](../README.md)를 따른다.

# 3. 기존 데이터 구조의 문제점

## 3.1 기존 분류 체계

기존 프로젝트는 다음 세 가지 축으로 데이터셋을 분류한다.

- Scale: S100, S1K, S10K, S100K

- Complexity: C1_Low, C2_Mid, C3_High

- Shape: Relational, Document, Sparse

기존 분류 체계는 유지한다.

## 3.2 논리 데이터 불일치

기존 데이터 모델은 Shape와 Complexity에 따라 표현하는 게임 데이터의 종류가 달라진다.

| Shape | C1 | C2 | C3 |
| - | - | - | - |
| Relational | 아이템 및 캐릭터 | 캐릭터 및 인벤토리 | 유저 및 다중 관계 |
| Document | 아이템 | 캐릭터 및 인벤토리 | 유저 및 중첩 캐릭터 |
| Sparse | 아이템 속성 | 엔티티 스탯 | 이벤트 로그 |

이로 인해 동일한 런타임 연산을 모든 데이터셋에서 수행하기 어렵다.

## 3.3 구체적인 문제

- Document C1에는 캐릭터 상태가 존재하지 않는다.

- Sparse C1에는 캐릭터 상태가 존재하지 않는다.

- Sparse C3는 런타임 상태가 아닌 이벤트 로그 중심이다.

- Relational C3에는 기본 HP 및 좌표 정보가 부족하다.

- Relational C2의 level 필드는 string이지만 Document C2에서는 int이다.

- 복잡도가 증가해도 기존 데이터 모델이 유지되지 않는다.

- Shape별 독립적인 데이터 생성은 논리적 데이터 불일치를 발생시킬 수 있다.

따라서 데이터 모델을 공통 논리 모델 중심으로 재설계한다.

# 4. 데이터 설계 기본 원칙

## 4.1 동일한 논리 데이터

모든 Shape와 엔진은 동일한 게임 상태를 표현해야 한다.

예를 들어 EntityId 100의 HP가 500이라면 모든 저장 형태에서 동일한 값을 유지해야 한다.

물리적인 레코드 수, 문서 수, 저장 크기는 달라도 된다.

## 4.2 누적 복잡도

복잡도는 기존 기능을 제거하는 방식이 아닌 누적 확장 방식으로 정의한다.

```text
C1 = 기본 상태 관리

C2 = C1 + 인벤토리 + 장비 + 상태이상

C3 = C2 + 스킬 + 퀘스트 + 엔티티 관계 + 가변 속성
```

C1에서 가능한 연산은 C2와 C3에서도 수행할 수 있어야 한다.

## 4.3 Master Data와 Runtime Data 분리

Master Data는 읽기 전용 게임 정의 데이터이다.

Runtime Data는 게임 실행 중 변경되는 상태 데이터이다.

## 4.4 결정론적 데이터 생성

모든 엔진은 동일한 초기 데이터와 동일한 명령 목록을 사용한다.

엔진별로 독립적인 난수 데이터를 생성하지 않는다.

## 4.5 데이터 원본 단일화

연구 B안의 DB 실험군에서는 DB를 런타임 상태의 원본 저장소로 사용한다.

별도의 전체 C# 상태 캐시를 사용하여 DB 연산을 우회하지 않는다.

단, 명시적으로 정의된 하이브리드 실험군은 예외로 한다.

# 5. 공통 데이터 아키텍처

## 5.1 전체 구조

```text
Canonical Data Generator
          |
          v
Canonical Game Dataset
          |
          +-- Master Data
          |
          +-- Runtime Data
          |
          +-- Relational Mapper
          |
          +-- Document Mapper
          |
          +-- Sparse Mapper (Phase 3.3)
                    |
                    v
              Format Builder
                    |
                    v
              저장 파일 재개방
                    |
                    v
             Canonical 역변환 및 검증
                    |
                    v
            DB + 물리 Manifest 발행
                    |
                    v
        런타임 세션 및 벤치마크 (Phase 4~)
```

## 5.2 구성 요소 역할

| 구성 요소 | 역할 |
| - | - |
| CanonicalDataSet | 공통 논리 데이터 정의 |
| CanonicalDataGenerator | 결정론적 초기 데이터 생성 |
| ShapeMapper | 논리 데이터를 물리적 저장 구조로 변환 |
| FormatBuilder | 실제 DB 및 데이터 파일 생성 |
| WorkloadGenerator | 테스트 명령 목록 생성 |
| BenchmarkEngine | 엔진별 연산 수행 |
| StateVerifier | 데이터 및 연산 결과 정합성 검증 |
| BenchmarkLogger | 측정 결과 기록 |

`CanonicalDataGenerator.Generate(spec)`가 반환한 논리 데이터와 초기 Manifest를 `V2DatasetBuilder.Build(result, spec, format, shape, outputRoot)`에 전달한다. SQLite와 LiteDB 모두 Relational·Document·Sparse를 지원한다. 발행 이후에는 `VerifyPublished(artifactDirectory, format, shape)`로 실제 저장 상태를 확인한다. 생성기에 Shape·Format·WorkloadSeed를 전달할 필요는 없다. [생성기](../Assets/01.Scripts/Builder/CanonicalDataGenerator.cs) · [V2 Builder](../Assets/01.Scripts/Builder/V2DatasetBuilder.cs)

## 5.3 연구 도메인

연구용 데이터는 가상의 RPG 전투 및 월드 시뮬레이션을 기반으로 한다.

실제 게임의 그래픽, 물리, 애니메이션 및 AI는 구현 범위에 포함하지 않는다.

게임에서 발생하는 데이터 접근 및 상태 변경만 재현한다.

# 6. Master Data 모델

## 6.1 모델 목록

| 모델 | 역할 | 도입 복잡도 |
| - | - | - |
| CharacterDefinition | 캐릭터 기본 정의 | C1 |
| ItemDefinition | 아이템 정의 | C1 |
| ZoneDefinition | 지역 정의 | C1 |
| ItemTag | 아이템 분류 태그 | C2 |
| StatusDefinition | 상태이상 정의 | C2 |
| EffectDefinition | 효과 정의 | C2 |
| ItemEffectLink | 아이템과 효과 연결 | C2 |
| SkillDefinition | 스킬 정의 | C3 |
| SkillEffectLink | 스킬과 효과 연결 | C3 |
| QuestDefinition | 퀘스트 정의 | C3 |
| QuestReward | 퀘스트 보상 정의 | C3 |
| LootTableEntry | 드롭 아이템 정의 | C3 |

## 6.2 주요 필드

| 모델 | 필드 |
| - | - |
| CharacterDefinition | DefinitionId, Name, EntityType, BaseHp, BaseMp, BaseAttack, BaseDefense |
| ItemDefinition | ItemId, Name, ItemType, Rarity, Price, RequiredLevel, BaseAttack, BaseDefense |
| ZoneDefinition | ZoneId, Name, ZoneType, RecommendedLevel |
| ItemTag | ItemId, TagId |
| StatusDefinition | StatusId, StatusType, MaxStacks, DefaultDuration |
| EffectDefinition | EffectId, EffectType, Value |
| ItemEffectLink | ItemId, EffectId |
| SkillDefinition | SkillId, Name, MpCost, Cooldown, TargetType |
| SkillEffectLink | SkillId, EffectId |
| QuestDefinition | QuestId, Name, QuestType, RequiredProgress |
| QuestReward | QuestId, ItemId, Quantity |
| LootTableEntry | LootTableId, ItemId, Weight |

Master Data는 런타임 벤치마크 시작 이후 변경하지 않는 것을 기본 정책으로 한다.

Master 컨테이너는 입력 목록을 복사해 읽기 전용으로 제공한다. 단일 키는 각 정의의 ID이고 복합 키는 `ItemTag(ItemId, TagId)`, `ItemEffectLink(ItemId, EffectId)`, `SkillEffectLink(SkillId, EffectId)`, `QuestReward(QuestId, ItemId)`, `LootTableEntry(LootTableId, ItemId)`다. `TagId`는 정의된 enum 값이며 `LootTableId`는 하나 이상의 행이 있는 드롭 그룹이다. [Master 모델](../Assets/01.Scripts/Data/Canonical/MasterDataModels.cs)

# 7. Runtime Data 모델

## 7.1 모델 목록

| 모델 | 역할 | 도입 복잡도 |
| - | - | - |
| EntityState | 엔티티 기본 상태 | C1 |
| TransformState | 위치 및 지역 상태 | C1 |
| WorldState | 월드 시간 및 난수 상태 | C1 |
| InventoryEntry | 아이템 소유 상태 | C2 |
| EquipmentState | 장비 장착 상태 | C2 |
| StatusInstance | 상태이상 인스턴스 | C2 |
| SkillState | 스킬 사용 상태 | C3 |
| QuestState | 퀘스트 진행 상태 | C3 |
| EntityRelation | 엔티티 간 관계 | C3 |
| PartyMember | 파티 구성 | C3 |
| EntityAttribute | 가변 속성 | C3 |

## 7.2 EntityState

```csharp
public class EntityState
{
    public int EntityId;
    public int DefinitionId;
    public EntityType EntityType;

    public int Level;

    public int CurrentHp;
    public int MaxHp;

    public int CurrentMp;
    public int MaxMp;

    public int Attack;
    public int Defense;

    public bool IsAlive;
}
```

## 7.3 TransformState

```csharp
public class TransformState
{
    public int EntityId;
    public int ZoneId;

    public float PosX;
    public float PosY;
    public float PosZ;
}
```

## 7.4 InventoryEntry

```csharp
public class InventoryEntry
{
    public int InstanceId;
    public int OwnerId;
    public int ItemId;

    public int Quantity;
    public int Durability;
}
```

## 7.5 EquipmentState

```csharp
public class EquipmentState
{
    public int EntityId;
    public SlotType SlotType;
    public int InstanceId;
}
```

## 7.6 StatusInstance

```csharp
public class StatusInstance
{
    public int InstanceId;
    public int EntityId;
    public int StatusId;

    public int Stacks;
    public int RemainingTicks;
}
```

## 7.7 SkillState

```csharp
public class SkillState
{
    public int EntityId;
    public int SkillId;
    public int RemainingCooldown;
}
```

## 7.8 QuestState

```csharp
public class QuestState
{
    public int EntityId;
    public int QuestId;

    public int Progress;
    public QuestProgressState State;
}
```

## 7.9 EntityRelation

```csharp
public class EntityRelation
{
    public int SourceId;
    public int TargetId;
    public RelationType RelationType;
}
```

## 7.10 PartyMember

```csharp
public class PartyMember
{
    public int PartyId;
    public int EntityId;
    public PartyRole Role;
}
```

## 7.11 EntityAttribute

```csharp
public enum AttributeValueType
{
    Integer,
    Real,
    Text,
    Boolean
}
```

```csharp
public class EntityAttribute
{
    public int EntityId;
    public int AttributeId;

    public AttributeValueType ValueType;

    public long IntValue;
    public double RealValue;
    public string TextValue;
}
```

Boolean은 `IntValue` 0/1, Integer는 `IntValue`, Real은 `RealValue`, Text는 `TextValue`를 사용한다. 비활성 숫자 슬롯은 0, 텍스트 슬롯은 null이다. 속성 부재, 0, false, 빈 문자열은 각각 구별한다. 예약 키 5는 실제 LootTable 그룹 ID를 가리키는 Integer 속성이다.

## 7.12 WorldState

```csharp
public class WorldState
{
    public long CurrentTick;
    public int CurrentTurn;

    public ulong RandomState;

    public int NextEntityId;
    public int NextInventoryInstanceId;
    public int NextStatusInstanceId;
}
```

현재 생성기가 초기화하는 SplitMix64 상태는 `ulong RandomState` 한 필드에 전부 들어간다. 저장 시 바이트 순서와 상위 비트의 보존을 검증한다.

ID 생성 상태 역시 롤백 및 재실행의 결정론적 결과를 위해 복구 대상에 포함한다.

## 7.13 데이터 불변 조건

- 모든 엔티티 ID는 유일해야 한다.

- 모든 참조 대상은 유효해야 한다.

- HP는 0 이상 MaxHp 이하여야 한다.

- MP는 0 이상 MaxMp 이하여야 한다.

- IsAlive는 HP 상태와 일치해야 한다.

- 인벤토리 수량은 음수가 될 수 없다.

- 수량이 0인 인벤토리 항목은 제거한다.

- 장착 아이템은 해당 엔티티가 소유해야 한다.

- 상태이상 중첩 수는 정의된 최대값을 초과할 수 없다.

- 엔티티 삭제 시 관련 하위 상태를 일관되게 처리해야 한다.

- Runtime의 키는 생성 후 유지한다. Transform은 Entity당 한 행이다. Entity·Inventory·Status는 각각 독립 ID 공간을 가지며 다음 ID는 같은 공간의 현존 최댓값을 초과한다. 비활성 공간에서 생성된 초기 카운터는 1이다.

- 복합 키는 `EquipmentState(EntityId, SlotType)`, `SkillState(EntityId, SkillId)`, `QuestState(EntityId, QuestId)`, `EntityRelation(SourceId, TargetId, RelationType)`, `PartyMember(PartyId, EntityId)`, `EntityAttribute(EntityId, AttributeId)`다. Entity의 타입은 정의와 일치해야 한다.

- 장비 슬롯은 MainHand(Weapon), Body(Armor) 두 종류다. 한 인벤토리 인스턴스는 최대 한 슬롯에 장착할 수 있다. 상태이상 한도는 같은 `(EntityId, StatusId)`의 모든 인스턴스 중첩 합계에 적용한다. 만료한 상태 행은 제거한다.

- 사망한 엔티티는 HP 0과 `IsAlive=false`로 남을 수 있다. 삭제 후에는 해당 엔티티를 소유자·대상으로 참조하는 행과 관계의 양쪽 끝을 모두 검증한다. 삭제 연산 자체는 런타임 세션에서 구현한다. [Runtime 모델](../Assets/01.Scripts/Data/Canonical/RuntimeDataModels.cs) · [Canonical 검증기](../Assets/01.Scripts/Data/Canonical/CanonicalStateValidator.cs)

# 8. 데이터 복잡도 정의

## 8.1 C1_Low

기본적인 런타임 상태 관리 성능을 검증한다.

포함 모델:

- CharacterDefinition

- ItemDefinition

- ZoneDefinition

- EntityState

- TransformState

- WorldState

주요 연산:

- 단건 상태 조회

- HP 및 MP 변경

- 좌표 변경

- 범위 검색

- 배치 상태 갱신

## 8.2 C2_Mid

C1의 모든 모델에 복합 상태 관리 모델을 추가한다.

추가 모델:

- InventoryEntry

- EquipmentState

- StatusInstance

- ItemTag

- StatusDefinition

- EffectDefinition

- ItemEffectLink

주요 연산:

- 인벤토리 조회

- 아이템 획득 및 소비

- 장비 변경

- 상태이상 추가 및 제거

- 장비 효과 조회

- 복합 트랜잭션

C2를 본 연구의 기본 대표 복잡도로 사용한다.

## 8.3 C3_High

C2의 모든 모델에 다중 시스템 관계를 추가한다.

추가 모델:

- SkillDefinition

- SkillEffectLink

- SkillState

- QuestDefinition

- QuestReward

- QuestState

- LootTableEntry

- EntityRelation

- PartyMember

- EntityAttribute

주요 연산:

- 다중 엔티티 상태 변경

- 광역 전투

- 스킬 사용

- 파티 집계

- 퀘스트 보상 지급

- 복합 관계 탐색

- 대규모 상태 복구

# 9. 데이터 저장 형태 정의

## 9.1 Relational

정규화된 관계형 데이터 구조이다.

각 엔티티와 하위 상태를 독립적인 테이블로 저장한다.

주요 특징:

- PK 및 FK 기반 관계

- 개별 필드 갱신

- JOIN 기반 관계 탐색

- 복합 인덱스

- 트랜잭션 기반 상태 변경

복합 식별자가 필요한 모델에는 복합 PK 또는 동일한 유일성 제약을 적용한다.

현재 SQLite 파일은 23개 논리 모델을 `v2_*` 테이블에 각각 저장하고 `v2_artifact_meta`를 한 행 추가한다. 비활성 복잡도의 테이블은 0행이다. 장비의 `(entity_id, instance_id)` FK는 인벤토리의 `UNIQUE(owner_id, instance_id)`를 참조한다. 쓰기 연결에서 FK를 활성화한 뒤 트랜잭션을 시작하며, 재개방 시 SQLite 무결성·FK 검사와 함께 작성 DDL이 요구하는 PK·FK·STRICT를 대조한다. 같은 DB 파일에서 Native 및 sqlite-net ORM 읽기를 검증했다. [관계형 DDL·매핑](../Assets/01.Scripts/Data/Mapping/RelationalMapper.cs) · [SQLite Builder](../Assets/01.Scripts/Builder/FormatBuilder/SqliteV2FormatBuilder.cs)

LiteDB Relational은 같은 23개 모델을 독립 컬렉션에 평면 BSON 문서로 저장하고 `v2_artifact_meta`를 한 건 추가한다. 단일 키는 Int32 `_id`다. 복합 키는 구성 요소를 순서대로 10자리 십진수로 연결한 문자열 `_id`로 저장하고, 재개방 때 별도 키 필드로 재계산한다. 장비의 `instance_id`에는 유니크 인덱스를 적용하며 참조 무결성과 장착자·인벤토리 소유자의 일치는 Canonical 검증기로 확인한다. 비어 있어 물리적으로 생성되지 않은 컬렉션은 0건이며 Manifest의 컬렉션별 건수 항목은 헤더를 포함해 24개다. [LiteDB 관계형 매핑](../Assets/01.Scripts/Data/Mapping/LiteDbRelationalMapper.cs) · [LiteDB Relational Builder](../Assets/01.Scripts/Builder/FormatBuilder/LiteDbRelationalV2FormatBuilder.cs)

LiteDB Relational의 `v2_artifact_meta`는 기존 v1 헤더가 쓰는 정확한 필드 집합과 BSON 타입을 확인한다. 알 수 없는 필드가 있거나 정수·문자열 필드에 BSON 문서나 배열이 들어 있으면 재개방에서 거부한다. [헤더 발행·재개방](../Assets/01.Scripts/Builder/FormatBuilder/LiteDbRelationalV2FormatBuilder.cs)

## 9.2 Document

엔티티 단위의 중첩 문서 구조이다.

```json
{
  "entity_id": 100,
  "definition_id": 10,
  "level": 25,
  "stats": {
    "hp": 500,
    "max_hp": 1000,
    "mp": 100,
    "max_mp": 200,
    "attack": 80,
    "defense": 30,
    "is_alive": true
  },
  "transform": {
    "zone_id": 1,
    "x": 10.5,
    "y": 20.3,
    "z": 0
  },
  "inventory": [
    {
      "instance_id": 1001,
      "item_id": 501,
      "quantity": 3,
      "durability": 100
    }
  ],
  "equipment": [
    {
      "slot_type": 1,
      "instance_id": 1001
    }
  ],
  "statuses": [
    {
      "instance_id": 2001,
      "status_id": 20,
      "stacks": 3,
      "remaining_ticks": 5
    }
  ]
}
```

위 예시는 전체 스키마가 아닌 저장 형태 설명용이다.

실제 문서에는 해당 복잡도에서 요구하는 모든 논리 필드를 포함한다.

기본 문서 루트는 Entity로 설정한다.

User 단위의 대형 중첩 문서는 별도 스트레스 테스트로 분리한다.

Master Data는 독립적인 컬렉션으로 유지한다.

LiteDB Document는 `v2_entities`의 Entity 문서 한 건에 스탯과 좌표, 인벤토리·장비·상태이상·스킬·퀘스트·관계·파티 멤버십·가변 속성을 저장한다. 관계는 SourceId의 문서에, 파티 멤버십은 해당 Entity 문서에 저장한다. 소유자는 루트 ID에서 복원한다. WorldState와 아티팩트 헤더는 독립 컬렉션의 단일 문서이며 Master 12종도 독립 컬렉션에 저장한다. 읽기 경로는 BSON 타입과 필수 필드·배열을 확인한다. [문서 매핑](../Assets/01.Scripts/Data/Mapping/DocumentMapper.cs) · [LiteDB Document Builder](../Assets/01.Scripts/Builder/FormatBuilder/LiteDbV2FormatBuilder.cs)

SQLite Document는 같은 문서 필드와 소유권으로 `v2_entities` 및 Master 12개 테이블에서 레코드당 한 행과 `payload TEXT`를 사용한다. `STRICT` 테이블에서 SQL PK와 JSON `_id`를 대조한다. WorldState와 내부 헤더는 별도 단일 행 테이블로 저장한다. 재개방 시 실제 JSON 토큰을 읽어 타입·필수 키·중복 키를 검사하고 Canonical로 복원한다. 0이 아닌 실수가 파싱 과정에서 0으로 반올림되면 재개방을 거부한다. 부호·지수만 다른 실제 0은 Canonical 해시의 0 정규화 규칙을 따른다. [SQLite Document 매핑](../Assets/01.Scripts/Data/Mapping/SqliteDocumentMapper.cs) · [SQLite Document Builder](../Assets/01.Scripts/Builder/FormatBuilder/SqliteDocumentV2FormatBuilder.cs)

지원하는 저장 조합은 `ulong RandomState`를 little-endian 8바이트 BLOB/Binary로 왕복한다. 부호 있는 64비트 정수, 유한 실수, false, null, 빈 문자열과 앞뒤 공백을 보존한다. 매핑과 분포 집계에 실제 키를 사용하여 비연속 Entity·Inventory ID를 처리한다.

## 9.3 Sparse

`SparseMapper`는 Canonical 데이터와 엔진 독립 메모리 표현을 양방향으로 변환한다. 기본 22개 모델은 관계형 매핑의 이름과 열 순서를 따르는 행으로 구성한다. 해당 복잡도에서 비활성화된 모델의 행 목록은 비어 있다. 기본 모델은 필수 필드 타입을 보존하고, 가변 속성은 C3의 `EntityAttribute`를 `EntityId → AttributeId → 타입과 값`으로 분리해 보존한다. `BaseTableNames`는 읽기 전용 목록이다. 내부 열 정의는 매퍼 초기화 때 복사하며, 관계형 테이블과 열 배열 참조는 Sparse 공개 API를 통해 노출되지 않는다. [Sparse Mapper](../Assets/01.Scripts/Data/Mapping/SparseMapper.cs)

활성 가변 값은 Integer `long`, Real `double`, Text `string`, Boolean `bool`로 표현한다. 키가 없는 상태와 값이 0, `false`, 빈 문자열인 상태를 구분한다. 활성 값에 `null`을 넣으면 변환을 거부한다. Canonical 역변환에서는 비활성 숫자 슬롯을 0으로, 비활성 문자열 슬롯을 `null`로 복원한다. 양방향에서 Canonical 검증을 수행한다.

아래는 타입별 속성을 설명하기 위한 예시다.

```json
{
  "entity_id": 100,
  "definition_id": 10,
  "entity_type": "HERO",
  "attributes": {
    "level": 25,
    "hp": 500,
    "max_hp": 1000,
    "mp": 100,
    "max_mp": 200,
    "attack": 80,
    "defense": 30,
    "is_alive": true,
    "zone_id": 1,
    "pos_x": 10.5,
    "pos_y": 20.3,
    "pos_z": 0,
    "critical_rate": 15,
    "fire_resistance": 20
  }
}
```

### 타입별 가변 속성

| 타입 | 추가 속성 예시 |
| - | - |
| HERO | CriticalRate, Luck, Experience |
| MONSTER | AggroRange, LootTableId, RespawnTime |
| NPC | DialogueId, Affinity, ShopId |
| BOSS | Phase, EnrageGauge, BreakGauge |
| SUMMON | SummonerId, RemainingLifetime |

### SQLite Sparse 저장 계약

SQLite Sparse는 `StorageSchemaVersion=1`에서 SQLite Relational의 헤더와 기본 모델 22개의 DDL을 재사용한다. Builder는 초기화 시 헤더와 기본 테이블의 열 배열을 복사하고, 전체 테이블 정의와 EAV 정의는 비공개로 유지한다. Sparse 파일 쓰기와 재개방 이후에도 기존 `RelationalMapper`의 테이블 정의, 열 순서, INSERT·SELECT 문은 동일하다. [SQLite Sparse Builder](../Assets/01.Scripts/Builder/FormatBuilder/SqliteSparseV2FormatBuilder.cs)

가변 속성은 `STRICT` 테이블 `v2_entity_attribute`에 키당 한 행으로 저장한다. 양의 Int32 `(entity_id, attribute_id)`가 복합 PK이며, `entity_id`는 `v2_entity_state`를 참조한다. `value_type`의 Integer·Real·Text·Boolean 태그 0·1·2·3에 따라 `int_value`·`real_value`·`text_value`·`bool_value` 중 한 열만 채운다. 비활성 열은 SQL `NULL`, 활성 값은 각각 Int64·유한 Double·문자열·0/1이다. C1·C2는 EAV 테이블을 비워 두고, C3에서 키가 빠진 상태는 행 없음으로 표현한다. 예약 키 5의 LootTable 그룹 참조는 Canonical 역변환에서 검증한다.

### LiteDB Sparse 저장 계약

LiteDB Sparse는 `StorageSchemaVersion=1`에서 헤더와 기본 22개 모델의 평면 BSON 구조와 `_id` 규칙을 LiteDB Relational에서 재사용한다. 쓰기에서는 `SparseMapper`가 만든 기본 행을 그대로 BSON 문서로 변환한다. Entity 문서의 `attributes`는 필수 BSON Document다. 속성 ID는 `a_`와 양의 Int32 ID의 ASCII 10자리 십진수를 연결한다. 값의 BSON `Int64`, 유한 `Double`, `String`, `Boolean`이 각각 논리 타입을 결정한다. 키 누락은 속성 부재이고 명시적 `Null`은 허용하지 않는다. C1·C2의 `attributes`는 빈 문서다. [LiteDB Sparse Mapper](../Assets/01.Scripts/Data/Mapping/LiteDbSparseMapper.cs)

가변 속성은 상위 Entity에 속하며 별도 컬렉션 없이 논리 건수에 포함된다. 재개방은 체크포인트된 LiteDB 5.0.20 v8 파일의 BSON 필드명을 먼저 검사해 같은 이름과 대소문자 별칭의 중복을 거부한다. 이어서 읽기 전용 Direct 연결에서 컬렉션·인덱스·타입·키를 검사하고, 복원한 Canonical에서 참조 무결성과 해시를 확인한다. [LiteDB Sparse Builder](../Assets/01.Scripts/Builder/FormatBuilder/LiteDbSparseV2FormatBuilder.cs) · [파일 BSON 검증](../Assets/01.Scripts/Builder/FormatBuilder/LiteDbSparseFileValidation.cs)

Sparse의 추가 속성 역시 동일한 Canonical Dataset에서 생성한다.

Relational 및 Document에서도 동일한 추가 속성의 논리적 값을 보존해야 한다.

## 9.4 비교 정책

Shape와 DB Engine은 독립적인 실험 변수로 취급한다.

SQLite는 Relational 형태만 사용하고 LiteDB는 Document 형태만 사용하는 식으로 비교 조건을 고정하지 않는다.

동일 Shape의 엔진 간 비교와 동일 엔진의 Shape 간 비교를 구분한다.

지원하지 않는 조합은 Unsupported로 기록한다.

Phase 3.5까지 다음 여섯 조합의 파일 발행을 구현했다. Phase 4에서는 재개방을 통과한 데이터로 선택 프로파일의 구현·정합성 검증과 측정을 진행할 수 있다. Phase 3.7 전수 검증과 V2 스키마 확정 상태는 별도로 기록한다.

| 포맷 | Relational | Document | Sparse |
| --- | --- | --- | --- |
| SQLite | 지원 완료 | 지원 완료 (Phase 3.1) | 지원 완료 (Phase 3.4) |
| LiteDB | 지원 완료 (Phase 3.2) | 지원 완료 | 지원 완료 (Phase 3.5) |

Phase 3.7의 필수 V2 데이터셋 범위는 위 SQLite·LiteDB 여섯 조합으로 한정한다. RocksDB는 A안에서 기존 V1 경로를 유지하고, C안에서는 Snapshot/Checkpoint의 별도 비교 후보로 둔다. RocksDB를 V2 비교군에 포함하려면 동일 Canonical 입력과 참조·상태 검증이 가능한 저장 경로를 후속 범위로 확정한다.

# 10. 데이터 규모 및 생성 규칙

## 10.1 Runtime Scale

Scale은 전체 Runtime Entity 수를 의미한다.

| Scale | 엔티티 수 |
| - | -: |
| S100 | 100 |
| S1K | 1,000 |
| S10K | 10,000 |
| S100K | 100,000 |

현재 생성기는 위 네 Scale을 지원한다. S1M은 향후 확장용으로 보류한다.

## 10.2 하위 데이터 생성 비율

| 모델 | FixedV1 생성 기준 | C1 | C2 | C3 |
| - | -: | :-: | :-: | :-: |
| EntityState | 1 | O | O | O |
| TransformState | 1 | O | O | O |
| InventoryEntry | 12 | - | O | O |
| EquipmentState | 2 | - | O | O |
| StatusInstance | 3 | - | O | O |
| SkillState | 6 | - | - | O |
| QuestState | 3 | - | - | O |
| EntityRelation | 2 | - | - | O |
| PartyMember | 0.5 | - | - | O |
| EntityAttribute | 8 | - | - | O |

기본 `FixedV1`은 인벤토리 12개와 MainHand·Body 장비 각 1개를 생성한다. `WeightedV1`은 §11.4에 따라 인벤토리 0~100개와 장비 0~2개를 생성한다. 장비 수는 소유 인벤토리 및 장착 가능 아이템 수를 초과할 수 없다. 실제 모델별 건수와 분포는 Manifest에 기록한다.

## 10.3 예상 논리 레코드 수

| Scale | C1 Runtime | C2 Runtime · FixedV1 | C3 Runtime · FixedV1 |
| - | -: | -: | -: |
| S100 | 201 | 1,901 | 3,851 |
| S1K | 2,001 | 19,001 | 38,501 |
| S10K | 20,001 | 190,001 | 385,001 |
| S100K | 200,001 | 1,900,001 | 3,850,001 |

엔티티 수를 N이라 하면 `FixedV1`의 Runtime 합계는 C1 `2N+1`, C2 `19N+1`, C3 `38.5N+1`이다. 모두 WorldState 한 건을 포함하며 Master는 별도 집계한다. `WeightedV1`의 Runtime 합계는 고정 프로파일의 인벤토리·장비 건수를 실제 생성 건수로 교체해 계산한다.

## 10.4 Master Data 기본 규모

| 모델 | 기본 개수 |
| - | -: |
| CharacterDefinition | 500 |
| ItemDefinition | 5,000 |
| EffectDefinition | 300 |
| StatusDefinition | 100 |
| SkillDefinition | 1,000 |
| QuestDefinition | 2,000 |
| ZoneDefinition | 100 |

기본 Master 프로파일 `RuntimeDefaultV1`의 논리 합계는 C1 **5,600건**, C2 **13,500건**, C3 **19,800건**이다. C2는 태그 5,000건, 상태 정의 100건, 효과 300건, 아이템 효과 연결 2,500건을 추가한다. C3는 스킬·효과 연결 각각 1,000건, 퀘스트·보상 각각 2,000건, 드롭 항목 300건을 추가한다.

B안과 C안에서는 같은 Complexity·DataSeed·프로파일에서 RuntimeScale과 무관하게 Master 내용과 규모를 고정한다.

A안은 Master 규모와 RuntimeScale을 독립적으로 기록한다. 현재 발행 V2에는 `RuntimeDefaultV1` Master 프로파일 하나만 존재한다. Phase 7은 기존 프로파일과 실제 모델별 건수를 사용하며, 별도의 MasterScale 데이터셋 생성·성능 추세 측정은 후속 범위로 유지한다.

## 10.5 활성 엔티티 수

| 프로파일 | 활성 엔티티 수 |
| - | -: |
| Active16 | 16 |
| Active64 | 64 |
| Active256 | 256 |
| Active1024 | 1,024 |
| ActiveAll | 전체 |

활성 엔티티 수는 전체 엔티티 수를 초과할 수 없다.

지원하지 않는 조합은 실행 대상에서 제외한다.

# 11. 데이터 분포 및 접근 패턴

## 11.1 데이터 분포

| 분포 | 설명 |
| - | - |
| Uniform | 균등 분포 |
| Weighted | 가중치 기반 분포 |
| Skewed | 일부 데이터에 집중 |
| Sparse | 타입별 가변 필드 |

## 11.2 접근 패턴

| 패턴 | 설명 |
| - | - |
| Uniform | 전체 엔티티에 균등 접근 |
| Hotspot | 일부 활성 엔티티에 집중 |
| Burst | 특정 틱에 다수 연산 발생 |
| Sequential | 연속된 ID 또는 범위 접근 |
| Random | 무작위 ID 접근 |

## 11.3 아이템 등급 분포

| 등급 | 구성 비율 | ItemDefinition 건수 |
| - | -: | -: |
| Common | 50% | 2,500 |
| Uncommon | 25% | 1,250 |
| Rare | 15% | 750 |
| Epic | 8% | 400 |
| Legendary | 2% | 100 |

등급별 매수를 고정한 뒤 C1 Master 난수 스트림으로 섞는다.

## 11.4 인벤토리 크기 분포

| 유형 | 비율 | 아이템 개수 |
| - | -: | -: |
| Empty | 10% | 0 |
| Small | 40% | 1\~8 |
| Normal | 40% | 9\~20 |
| Large | 9% | 21\~40 |
| Extreme | 1% | 41\~100 |

`WeightedV1`은 위 비율로 구간을 정확히 배정해 섞은 뒤 구간 내 크기를 균등한 정수로 뽑는다. 인벤토리 평균 기대값은 11.05개이며 실제 건수는 시드에 따라 달라진다. 인벤토리가 하나 이상이면 첫 행을 MainHand에, 둘 이상이면 둘째 행을 Body에 장착한다. 비교 기본값은 엔티티당 12개를 고정하는 `FixedV1`이다.

## 11.5 조회 선택도

조회 조건은 다음 선택도를 목표로 생성한다.

- 0%

- 0.01%

- 0.1%

- 1%

- 10%

- 50%

- 100%

목표 선택도와 실제 반환 비율을 함께 기록한다.

## 11.6 Seed 정책

`CanonicalDataSpec`은 `RuntimeScale`, `Complexity`, `MasterProfile`, `DataSeed`, `Distribution`을 가진다. 기본 `DataSeed`는 42이며 부호 있는 32비트 값을 보존한다. WorkloadSeed의 기본값 100은 후속 워크로드 입력에 둔다.

생성기 버전 1은 SplitMix64를 사용한다. Master C1~C3은 각각 스트림 1·2·3, Runtime C1~C3은 11·12·13을 사용한다. 초기 상태는 `Mix(((ulong)streamId << 32) | unchecked((uint)dataSeed))`다. 스트림 21의 초기값을 `WorldState.RandomState`에 저장하며 생성 중 소비하지 않는다. Seed 42의 초기 값은 `0xD0B9BC28F45715F1`이다.

같은 Seed·Scale·프로파일에서 복잡도를 높이면 하위 단계의 행과 값이 보존된다. 하위 단계 투영을 비교할 때 비활성 Inventory/Status의 다음 ID만 1로 정규화한다. 실제 상태 해시는 모든 카운터를 포함한다. Shape Mapper와 Format Builder는 한 번 만든 Canonical 데이터를 소비한다. [생성 요청](../Assets/01.Scripts/Builder/CanonicalDataSpec.cs) · [결정론적 생성기](../Assets/01.Scripts/Builder/CanonicalDataGenerator.cs)

# 12. 연구 B안 구현 명세

## 12.1 연구 목적

In-Memory DB를 게임 런타임 상태의 원본 저장소로 사용했을 때 실시간 게임 환경에 적용 가능한지 검증한다.

## 12.2 비교 엔진

| 엔진 | 구현 방식 | 우선순위 |
| - | - | - |
| C# Collection | Dictionary + LINQ | 필수 |
| C# Optimized Collection | 직접 반복문, 보조 인덱스, 재사용 버퍼 | 필수 |
| SQLite Native | :memory: + Prepared Statement | 필수 |
| SQLite ORM | :memory: + sqlite-net | 필수 |
| LiteDB | MemoryStream | 필수 |
| Unity NativeArray | 연속 메모리 관리 | 선택 |
| Unity ECS | ECS 상태 관리 | 보류 |

## 12.3 Hot-Path

| ID | 테스트 | 복잡도 |
| - | - | - |
| B-H01 | EntityId로 존재 여부와 현재 HP 조회 | C1\~C3 |
| B-H02 | 양수 피해량만큼 HP를 0까지 감소시키고 IsAlive를 함께 갱신 | C1\~C3 |
| B-H03 | 유한한 Single X·Y 갱신, Zone·Z 보존 | C1\~C3 |
| B-H04 | Level·현재/최대 HP·MP·Attack·Defense·IsAlive Projection | C1\~C3 |
| B-H05 | MainHand → 소유 Inventory Instance → ItemDefinition → ItemEffectLink → EffectDefinition, InstanceId·ItemId·내구도 및 EffectId 순 효과 조회 | C2\~C3 |
| B-H06 | EntityId·StatusInstanceId의 지속시간을 1 감소시키고 만료 시 제거 | C2\~C3 |
| B-H07 | 스킬 쿨다운 조회 후 양수는 1 감소·갱신, 0은 그대로 반환하고 쓰기 생략 | C3 |
| B-H08 | 서로 다른 Entity 16개의 X·Y 원자적 배치 갱신, 실패 시 전체 복구 | C1\~C3 |
| B-H09 | 같은 Zone의 양 끝 포함 X·Y 사각 범위 검색, EntityId 오름차순 | C1\~C3 |
| B-H10 | HP 피해 및 같은 Entity의 상태 지속시간 감소를 한 트랜잭션에서 실행, 두 번째 키 실패 시 첫 변경까지 복구 | C2\~C3 |

실제 연산별 입력·반환 규칙과 경계 명령은 [HotPathWorkload.cs](../Assets/01.Scripts/ResearchB/HotPathWorkload.cs) 및 [HotPathSession.cs](../Assets/01.Scripts/ResearchB/HotPathSession.cs)를 기준으로 한다. 모든 비교군은 같은 Canonical 키와 결정론적 WorkloadSeed를 사용한다.

## 12.4 Cold-Path

| ID | 테스트 | 복잡도 |
| - | - | - |
| B-C01 | OwnerId·최소 Rarity·선택 ItemType의 Inventory/ItemDefinition 탐색, InstanceId 오름차순 | C2\~C3 |
| B-C02 | Rarity·RequiredLevel·선택 ItemType 조건, Price/ItemId 오름차순 및 원문 Name 반환 | C1\~C3 |
| B-C03 | 양수 수량의 아이템 획득, 새 InstanceId 할당 및 내구도 100, 자동 스택 병합 없음 | C2\~C3 |
| B-C04 | 소유 Consumable 소비, 장착 중 또는 초과 소비 거부, 잔여 수량 0이면 삭제 | C2\~C3 |
| B-C05 | MainHand=Weapon·Body=Armor 및 소유권 검사, 장착·교체·해제, 동일 장착은 무변경 | C2\~C3 |
| B-C06 | StatusDefinition의 합산 MaxStacks 검사, 양수 지속시간 및 새 StatusInstanceId 부여, 소유 상태 제거 | C2\~C3 |
| B-C07 | PartyMember → EntityState의 실제 멤버·생존 수와 HP/MP 등 스탯 합산 | C3 |
| B-C08 | 퀘스트 진행·완료 및 QuestReward 전체 지급, 중복 보상 거부, 실패 시 모든 지급과 ID 복구 | C3 |
| B-C09 | 정의 기반 Entity·Transform 생성과 NextEntityId 할당, 삭제 시 모든 소속 행 및 양방향 관계·파티 멤버십 제거 | C1\~C3 |
| B-C10 | 전체/생존 Entity 수·HP/MP 합계·Zone별 건수와 WorldState Tick(Int64)·Turn(Int32) | C1\~C3 |

실제 입력·반환 타입·상태 코드·경계 fixture는 [ColdPathWorkload.cs](../Assets/01.Scripts/ResearchB/ColdPathWorkload.cs) 및 [MixedPathWorkload.cs](../Assets/01.Scripts/ResearchB/MixedPathWorkload.cs)에 정의한다. 원자적 명령 실패는 부분 갱신이나 ID 소모를 남기지 않으며, 정수 합계와 ID·수량의 범위를 검증한다. Mixed의 HP/MP 변경은 M01 명령을 재사용한다.

## 12.5 Mixed-Path

실제 게임 틱에서 발생하는 읽기 및 쓰기 혼합 연산을 재현한다.

### C3 기본 워크로드

| 연산 | 비율 |
| - | -: |
| 좌표 갱신 | 30% |
| 상태 조회 | 25% |
| HP/MP 변경 | 15% |
| 전투 관계 조회 | 10% |
| 상태이상 갱신 | 10% |
| 스킬 상태 갱신 | 5% |
| 조건 검색 | 3% |
| 인벤토리 트랜잭션 | 2% |

C1과 C2는 지원하는 연산만으로 독립적인 프로파일을 정의한다.

### 기본 실행 설정

| 항목 | 기본값 |
| - | - |
| RuntimeScale | S10K |
| Complexity | C2_Mid |
| ActiveEntityCount | 64 |
| TargetTickRate | 60Hz |
| WarmupTicks | 300 |
| MeasureTicks | 3,600 |
| AccessPattern | Hotspot |
| TransactionMode | PerTick |
| IndexProfile | Standard |

위 설정은 초기 벤치마크 프로파일이다.

실제 실행 결과를 바탕으로 조정할 수 있다.

## 12.6 프레임 예산

60FPS 기준 전체 프레임 예산은 약 16.67ms이다.

| 데이터 처리 시간 | 프레임 예산 점유율 |
| - | -: |
| 0.1ms | 0.6% |
| 0.5ms | 3% |
| 1ms | 6% |
| 2ms | 12% |
| 4ms | 24% |
| 8ms | 48% |

다음 지표를 우선적으로 평가한다.

- Tick Average

- Tick P95

- Tick P99

- Tick Max

- Managed Bytes/Tick

- Main Thread Occupancy

- Deadline Miss Rate

- GC Count

- Process Memory

단건 연산 성능과 전체 틱 처리 성능을 구분한다.

측정 결과가 목표 예산을 초과하더라도 실험 실패로 간주하지 않는다.

이는 아키텍처 적용 가능성을 판단하기 위한 연구 결과이다.

# 13. 연구 C안 구현 명세

## 13.1 연구 목적

B안과 동일한 런타임 데이터 및 명령을 사용하여 게임 상태 저장과 복구 성능을 검증한다.

## 13.2 연구 유형

| 유형 | 목적 |
| - | - |
| C-Transaction | 미커밋 트랜잭션 취소 |
| C-History | 커밋된 과거 상태 복구 |
| C-UndoRedo | 과거 및 미래 상태 이동 |
| C-Branch | 복구 후 새로운 실행 분기 |
| C-SaveLoad | 상태 저장 및 재로드 |

트랜잭션 롤백과 커밋된 과거 상태 복구는 서로 다른 실험으로 취급한다.

## 13.3 체크포인트 모델

```csharp
public class CheckpointInfo
{
    public long CheckpointId;
    public long ParentCheckpointId;
    public int Turn;
    public long Tick;

    public int CommandCount;
    public string TraceHash;
    public string StateHash;
}
```

Phase 6의 실제 구현은 양수 Int64 체크포인트 ID, 부모 ID, 현재 커서, 최대 유지 전이 수와 실제 Canonical SHA-256을 사용한다. 명령의 기대 결과 상태 및 typed Trace를 보존해 저장 이력을 다시 재생할 수 있게 한다.

## 13.4 공통 명령 모델

```csharp
public class GameCommand
{
    public long CommandId;
    public long Tick;

    public int CommandType;

    public int SourceId;
    public int TargetId;

    public int Parameter1;
    public int Parameter2;
}
```

위 모델은 최소 예시이다.

복합 명령을 표현하기 위한 Typed Payload 또는 별도의 명령 구조를 추가할 수 있다.

## 13.5 복구 대상

- HP 및 MP

- 좌표 및 지역

- 인벤토리

- 장비

- 상태이상

- 스킬 쿨다운

- 퀘스트 진행도

- 엔티티 관계

- 파티 멤버십

- 가변 속성

- 생성 및 삭제된 엔티티

- 현재 턴 및 틱

- 난수 생성기 상태

- ID 생성기 상태

읽기 전용 Master Data는 복구 대상에서 제외한다.

## 13.6 롤백 테스트

| ID | 테스트 |
| - | - |
| C-R01 | H02·M01에서 변경한 HP·MP 및 생존 상태 복구 |
| C-R02 | H03 좌표 변경, PeekPosition·H09 결과 복구 |
| C-R03 | C04 소비·소진 삭제, Inventory Instance·수량·소유자 및 C03 신규 ID 복구 |
| C-R04 | C06 추가·제거 및 H06 만료, C3의 H07 쿨다운 복구 |
| C-R05 | 치명 피해로 HP=0·IsAlive=false에 도달한 실제 사망 상태 복구 |
| C-R06 | 동일 16개 Entity에 대한 광역 피해·이동을 한 틱에서 실행하고 원자적 복구 |
| C-R07 | C08 다중 QuestReward 지급 중 FailAfter=1 주입, 진행도·지급 행·NextId 복원 및 재시도 |
| C-R08 | 커밋 이력에서 1턴·N턴 이전 목표 해시와 Tick·Turn·PRNG·ID 복구, 깊이 경계 |
| C-R09 | 반복 Undo/Redo의 목표 해시 및 경계 무변경 |
| C-R10 | 과거 상태에서 실패 분기의 기존 Redo 유지, 정상 새로운 분기의 Redo 폐기 및 신규 체크포인트 |

기대 상태는 독립 Collection 기준 실행과 초기·커밋별 Canonical SHA-256으로 대조한다. 추가 회귀는 참조가 많은 Entity 삭제·복구, 높은 Int64 Tick, 상위 비트를 포함한 UInt64 난수 상태, 세 ID 카운터 및 이력 Cursor 저장·재개방·분기를 포함한다. 실제 실행 계약과 비교군별 지원 범위는 [Phase 6 배치](../Assets/01.Scripts/Editor/ResearchCPhase6Validation.cs)의 구현을 기준으로 한다.

## 13.7 실험 변수

| 변수 | 값 |
| - | - |
| HistoryDepth | 1, 10, 30, 100 |
| MutationRate | 1%, 10%, 50%, 100% |
| CommandsPerTurn | 10, 100, 1,000 |
| UndoRedoCycles | 10, 100, 1,000 |

MutationRate는 한 턴 동안 변경되는 고유 Runtime Entity의 비율로 정의한다.

실제 변경된 레코드 수 및 필드 수도 별도로 기록한다.

## 13.8 비교 방식

| 방식 | 역할 |
| - | - |
| SQLite Savepoint | 미커밋 상태 복구 |
| SQLite Change Log | 커밋된 변경 이력 복구 |
| SQLite Snapshot | 전체 상태 저장 및 복구 |
| LiteDB Transaction | 미커밋 상태 복구 |
| LiteDB History | 변경 이력 기반 복구 |
| C# Deep Copy | 전체 상태 복제 |
| C# Command Pattern | 역연산 기반 복구 |
| C# Delta Snapshot | 변경분 기반 복구 |
| RocksDB Snapshot/Checkpoint | §9.4의 후속 범위에 해당하는 선택 비교 |

SQLite Savepoint는 커밋된 과거 상태의 자동 복구 또는 Redo 기능을 제공하는 것으로 간주하지 않는다.

RocksDB Snapshot 역시 독립적인 Undo/Redo 구현과 동일하게 취급하지 않는다.

Phase 6에서는 C# Command Pattern의 명령별 이전 상태 및 실제 명령 재실행, Delta Snapshot의 키별 양방향 변경분, LiteDB History의 실제 BSON 문서별 이전·이후 이미지를 사용한다. C# 변경 이력의 기록 대상은 실제 대상 엔티티 및 관련 변경 레코드와 WorldState이며 복구 시 컬렉션 세션 및 보조 인덱스를 재구성한다. 이 비용과 SQLite Snapshot·Change Log 및 LiteDB의 실제 트랜잭션 비용을 연구 측정에서 각각 구분한다.

C 전용 저장 형식은 원본 데이터의 DatasetId와 초기 Canonical 해시, 현재 상태·모델별 건수·파일 SHA-256, Engine·Shape·복구 방식을 기록한다. StateOnly의 Portable Runtime 데이터 및 SQLite native backup을 보호된 발행 경로 외부에서 저장·재개방한다. WithHistory의 portable 방식은 유지한 체크포인트 상태와 정확한 typed 명령 입력·기대 상태를 저장하며 실제 비교 전략을 다시 생성하고 가장 오래된 체크포인트부터 재생한 후 기존 Cursor를 복원한다. 이력 저장 파일의 크기와 메모리 이력 크기는 서로 다른 지표다.

## 13.9 측정 지표

- Checkpoint Creation Time

- Rollback Time

- Undo Time

- Redo Time

- Save Time

- Load Time

- History Memory

- Peak Memory

- Storage Size

- State Verification Result

상태 복구에 필요한 사전 이력 기록 비용도 측정 대상에 포함한다.

# 14. 연구 A안 구현 명세

## 14.1 연구 목적

공통 Master Data를 대상으로 전체 로드 및 조건 조회 성능을 비교한다.

## 14.2 기존 시스템 재사용

다음 기존 시스템을 우선적으로 재사용한다.

- QuerySpec

- QueryResult

- IQueryEngine

- IQueryBenchmarkSession

- BenchmarkDataSpec

- BenchmarkRunner

- BenchmarkLogger

- BulkLoadRegistry

- SqliteNativeConnection

실제 소스를 확인하여 호환성을 검토한 뒤 필요한 부분만 수정한다.

Phase 7의 V2 경로는 `QueryResult.IsEquivalentToStrict` 및 `MResultAdapter`의 명시적 결과 스키마에 따라 필수 컬럼·타입·값·행 수·정렬·Scalar를 대조한다. `BenchmarkTestManager`의 V1 검증 불일치 로그는 `VerificationFailed`로 기록한다. 새 V2 측정에는 `BenchmarkRunner.MeasureQuerySession`의 선택적 결과 검증 콜백을 적용하여 워밍업 및 실제 측정 반복마다 독립 기대 결과를 비교하고, 불일치한 표본은 유효 성능 집계에서 제외한다. 검증 콜백의 시간과 관리 할당량은 조회 측정 구간에서 제외한다. A-01 반복 적재에서도 모델 건수와 MasterHashV1을 대조한다. [결과 비교](../Assets/01.Scripts/Query/QueryResult.cs) · [A안 검증 및 로깅](../Assets/01.Scripts/Bulk%20Loading/BenchmarkTestManager.cs) · [Phase 7 배치](../Assets/01.Scripts/Editor/ResearchAPhase7Validation.cs)

## 14.3 테스트 목록

| ID | 테스트 |
| - | - |
| A-01 | Master 12개 모델 중 활성 모델의 전체 typed 불변 적재, 모델별 건수·키·참조·MasterHashV1 |
| A-02 | 정의 PK 또는 관계 복합 PK의 전체 필드 단건 조회, 없는 키는 성공·0행 |
| A-03 | ItemId 닫힌 구간 검색, item_id·name·price·rarity, ItemId 오름차순 |
| A-04 | Weapon·Rarity>=Rare·RequiredLevel<=40 복합 필터, item_id·name·item_type·rarity·required_level·price, ItemId 오름차순 |
| A-05 | A-04 동일 필터 및 컬럼, Price ASC/DESC와 ItemId ASC 보조 정렬 |
| A-06 | ItemDefinition→ItemEffectLink→EffectDefinition inner join, 아이템/효과 필드와 EffectId 오름차순 (C2~C3) |
| A-07 | QuestDefinition→QuestReward→ItemDefinition inner join, ItemEffectLink→EffectDefinition LEFT JOIN, 효과 없는 보상 유지 및 ItemId/EffectId 순 (C3) |
| A-08 | ItemId 기준 price Int32 단일 Scalar/컬럼, 없는 키는 0행·Scalar 미설정 |
| A-09 | 동일 복합 필터의 Count 및 Sum(price) 한 행, Int64·nullable Int64 |
| A-10 | MasterAttributeFixtureV1의 ItemId/AttributeId·존재 여부·명시적 종류·값 |

실제 입력 키, 출력 컬럼·타입, 정렬 및 경계 사례는 [MasterQuery.cs](../Assets/01.Scripts/ResearchA/MasterQuery.cs)와 [MasterQueryWorkload.cs](../Assets/01.Scripts/ResearchA/MasterQueryWorkload.cs)의 공통 계획 및 독립 기대 결과를 사용한다. A-01은 [MasterBulkLoad.cs](../Assets/01.Scripts/ResearchA/MasterBulkLoad.cs), A-10은 [MasterAttributeFixture.cs](../Assets/01.Scripts/ResearchA/MasterAttributeFixture.cs)의 실제 구현을 재사용한다.

A-09는 동일 복합 조건의 `COUNT(*)` Int64 및 `SUM(price)` nullable Int64 두 컬럼을 한 행으로 반환한다. 빈 입력은 Count=0, Sum=null이다. A-10은 별도 `MasterAttributeFixtureV1`의 양수 `(ItemId, AttributeId)` 키와 Integer(Int64)·Real(Double)·Text·Boolean·Null의 명시적 종류를 사용한다. 존재 여부와 명시적 null, 0, false, 문자열 "0"을 구분한다. C3의 `EntityAttribute`는 Runtime 모델이며 정식 V2 Master의 A-10은 미지원으로 기록한다. 기존 발행 Master 스키마는 유지한다.

## 14.4 비교 엔진

- SQLite Native

- SQLite ORM

- LiteDB

- RocksDB는 기존 V1 비교군으로 유지한다. 기존 A안의 벌크 로드와 조회는 `Assets/StreamingAssets/RocksDB/<Shape>/<Scale>/GameData_<Scale>_<Complexity>_<Shape>/`를 사용한다. 2026-12-18 로컬 확인에서 Relational·Document·Sparse × 4 Scale × C1~C3의 기존 묶음 36개를 확인했고, 각각의 복제본을 읽기 전용으로 열어 키 조회를 검증했다. [기존 A안 RocksDB 조회](../Assets/01.Scripts/Query/QueryEngines/RocksDbQueryEngine.cs) · [기존 V1 생성 메뉴](../Assets/01.Scripts/Builder/Editor/DBGenerator.cs)
- 기존 RocksDB 발행물은 Git에서 제외돼 있다. 다른 체크아웃에서 V1 데이터가 필요하면 기존 V1 생성 메뉴로 준비한다. A안의 V1 RocksDB 결과는 V2 공통 Master Data 비교와 별도로 기록한다. V2 비교 편입 조건은 §9.4를 따른다.

FlatBuffers, MessagePack, Raw Binary, JSON의 추가 조회 최적화는 후순위로 유지한다.

기존 구현을 삭제하지 않는다.

# 15. 공통 벤치마크 정책

## 15.1 인덱스 프로파일

| 프로파일 | 정의 |
| - | - |
| I0_Minimal | PK 및 필수 유일성 제약 |
| I1_Standard | 일반적인 검색용 보조 인덱스 |
| I2_Optimized | 복합 인덱스 및 엔진별 최적화 |

인덱스의 생성 비용과 수정 시 유지 비용을 구분하여 기록한다.

C# Collection의 보조 인덱스도 동일한 기준으로 관리한다.

Phase 4 Hot-Path의 `I1_Standard`는 기본 키·필수 유일성 제약과 `Transform(zone_id)` 단일 검색용 보조 인덱스다. SQLite Relational·Sparse는 `zone_id` 일반 인덱스, SQLite Document는 `transform.zone_id` JSON 식 인덱스, LiteDB는 동일 필드의 단일 인덱스, 두 C# 기준군은 Zone별 보조 조회 구조를 사용한다. H09의 X·Y 범위 조건은 Zone 후보에 적용한다. 좌표를 포함하는 복합 인덱스는 별도 `I2_Optimized` 프로파일에서 측정한다.

## 15.2 트랜잭션 프로파일

| 프로파일 | 정의 |
| - | - |
| Single | 단일 연산 단위 |
| Batch16 | 16개 연산 단위 |
| Batch64 | 64개 연산 단위 |
| Batch256 | 256개 연산 단위 |
| PerTick | 게임 틱 단위 |

엔진별로 동일한 논리적 원자성 범위를 유지한다.

원자성을 제공하지 않는 구현은 별도 비교군으로 구분한다.

## 15.3 실행 조건

- 동일한 초기 데이터 사용

- 동일한 명령 목록 사용

- 동일한 반환 데이터 의미 유지

- 동일한 트랜잭션 경계 유지

- 동일한 인덱스 프로파일 적용

- 동일한 측정 반복 횟수 적용

- 측정 시작 전 워밍업 수행

- 검증 연산은 측정 시간에서 제외

- 테스트 간 초기 상태 복원

- 측정 중 불필요한 콘솔 출력 금지

- 실패 및 취소 결과도 기록

## 15.4 측정 지표

| 지표 | 설명 |
| - | - |
| AverageMs | 평균 실행 시간 |
| MedianMs | 중앙값 |
| P95Ms | 95번째 백분위 |
| P99Ms | 99번째 백분위 |
| MaxMs | 최대 실행 시간 |
| OperationsPerSecond | 초당 처리 연산 |
| ManagedBytesPerOp | 연산당 관리 힙 할당 |
| ManagedBytesPerTick | 틱당 관리 힙 할당 |
| GCGen0 | Gen0 GC 횟수 |
| GCGen1 | Gen1 GC 횟수 |
| GCGen2 | Gen2 GC 횟수 |
| ManagedHeapSize | 관리 힙 크기 |
| NativeMemory | 측정 가능한 네이티브 메모리 |
| ProcessMemory | 프로세스 메모리 |
| PeakMemory | 최대 메모리 |
| HydrationTime | 초기 메모리 적재 시간 |
| DataSourceSize | 데이터 소스 크기 |
| VerificationStatus | 정합성 검증 결과 |

관리 힙 할당량이 0이라고 해서 전체 메모리 할당량이 0이라고 판단하지 않는다.

지원하지 않는 측정 지표는 0이 아닌 측정 불가 상태로 기록한다.

## 15.5 실험 매트릭스 정책

모든 실험 변수의 전수 조합을 기본 실행 대상으로 사용하지 않는다.

기본 프로파일을 기준으로 하나의 주요 실험 변수를 변경하는 방식을 우선한다.

예시:

- Scale 증가 실험

- Complexity 증가 실험

- ActiveEntityCount 증가 실험

- IndexProfile 변경 실험

- TransactionMode 변경 실험

- Shape 변경 실험

- HistoryDepth 증가 실험

# 16. 데이터 정합성 검증

## 16.1 검증 단계

```text
초기 데이터 생성
    ↓
초기 상태 검증
    ↓
공통 명령 실행
    ↓
연산 결과 검증
    ↓
최종 상태 검증
    ↓
롤백 또는 복구
    ↓
복구 상태 검증
```

## 16.2 검증 항목

- Entity Count

- Inventory Count

- Status Count

- Total HP

- Total MP

- Total Item Quantity

- Reference Integrity

- Canonical State Hash

## 16.3 Canonical State Hash

`CanonicalStateHash` 형식 버전 1은 SHA-256을 사용한다. 도메인 태그 `SQLiteMemoryEngine.CanonicalState.V1`, 형식 버전, 논리 스키마 버전, Complexity, Master·Runtime 섹션을 순서대로 기록한다. 각 모델은 고정 태그와 행 수를 가진다. 행은 단일·복합 키로 정렬하고, 중복 키나 null 행은 거부한다.

숫자는 고정 폭 little-endian, Boolean은 1바이트, 문자열은 32비트 UTF-8 바이트 길이와 본문을 사용한다. null 길이는 -1, 빈 문자열 길이는 0이다. 잘못된 UTF-16은 오류로 처리한다. 유한 실수의 IEEE 비트 패턴을 사용하되 `-0/+0`은 정규화한다. 속성별 타입·값, WorldState의 PRNG 상태와 다음 ID를 모두 포함한다. [Canonical 해시 구현](../Assets/01.Scripts/Data/Canonical/CanonicalStateHash.cs)

발행 전에는 쓰기 연결을 닫고 새 읽기 전용 연결에서 실제 행·문서를 읽어 Canonical로 복원한다. 헤더, 상태 불변 조건, 모델별 논리 건수와 물리 건수, 원본 상태 해시를 대조한다. 발행 후에도 DB와 Manifest를 다시 열어 같은 조건과 실제 DB 크기를 검증한다. SQLite는 `PRAGMA integrity_check`를 수행한다. SQLite Relational은 `foreign_key_check`와 PK·FK·STRICT를 대조하고, SQLite Document는 작성 DDL의 PK·STRICT·JSON 및 WorldState 제약과 실제 JSON을 확인한다. SQLite Sparse는 `foreign_key_check`, 실제 테이블 DDL과 EAV 값의 타입·NULL 조건을 확인하고 `SparseMapper.FromSparse`로 Canonical을 복원한다. LiteDB Relational은 컬렉션별 `_id`와 장비 유니크 인덱스, 내부 헤더의 허용 필드와 BSON 타입을 확인한다.

Seed 42와 `FixedV1`의 기준 해시는 다음과 같다. SQLite와 LiteDB의 실제 역변환에서 같은 해시를 확인했다.

| 데이터셋 | 상태 해시 |
| - | - |
| S100/C2 | `43654f353d956335fa3e0e392c15bbc8eebecefb03ab5fba5c11e50189da7acc` |
| S100/C3 | `8e37e67c679a54620a0d4727f0f6810d80ab60509b8fca0b0280bb5aae8ecffd` |
| S10K/C2 | `ababb3312013309626e12dfc37fc0ef0c4252b9b0d57ae7c348c0e1668fcd0ae` |

검증 결과가 일치하지 않는 경우 해당 벤치마크 결과를 유효한 성능 결과로 처리하지 않는다.

## 16.4 실패 검증

복합 트랜잭션의 중간 단계에서 의도적으로 실패를 발생시켜 부분 상태 변경이 남아 있는지 확인한다.

성공 경로뿐만 아니라 실패 및 취소 경로도 검증한다.

파일 검증에서는 요청과 Manifest 불일치, 누락 파일, 내부 헤더 버전 불일치, 데이터 손상, 실제 상태 해시 불일치 및 SQLite 제약 누락을 검출한다. 쓰기 실패·취소·동일 목적지 경합 후 기존 아티팩트의 내용과 검증 결과를 대조한다.

## 16.5 Unity 배치 검증

Unity `6000.3.14f1`에서 V1 생성물을 제외한 격리 프로젝트로 배치 검증을 실행했다. Phase 3.3은 C1~C3 수동 fixture와 Seed 42의 S100 C1~C3 × FixedV1/WeightedV1 여섯 요청에서 Sparse 메모리 왕복의 Canonical 해시와 모델별 건수를 대조했다. 기본 모델 이름의 변경 시도가 차단되고 Relational Mapper의 테이블 순서, 열 이름·순서, INSERT·SELECT 문이 그대로인지 검증했다.

Phase 3.4는 같은 S100 여섯 요청을 SQLite Sparse로 임시 발행했다. 새 읽기 전용 연결로 재개방해 Canonical 해시와 모델별 논리·물리 건수를 대조하고, DatasetId와 논리 상태가 기존 네 조합에서 얻은 값과 일치함을 확인했다. 회귀 검증은 EAV의 PK·FK·STRICT·CHECK 누락과 유효한 값만 바꾼 파일을 거부한다. 공개 스키마 참조가 제거됐음을 확인하고 Sparse 파일 쓰기·재개방 전후의 Relational Mapper 테이블·열·DDL·INSERT·SELECT 및 실제 Sparse 파일의 기본 DDL을 대조한다.

Phase 3.5는 같은 S100 여섯 요청을 LiteDB Sparse로 임시 발행하고 재개방했다. DatasetId·Canonical 해시·모델별 논리 건수는 기존 다섯 조합과 일치했다. 물리 문서 수는 저장된 속성을 제외한 기본 22개 모델과 헤더의 합계다. 실제 파일에서 원래 값과 같은 중복 키 및 대소문자 별칭을 재개방 단계에서 거부하고, 여러 데이터 페이지에 걸친 정상 BSON 문서가 복원됨을 확인했다.

Phase 3.6은 디스크에 쓰지 않고 144개 고유 경로와 24개 DatasetId를 확인했다. Seed 42 S100/C2의 두 분포와 여섯 저장 조합은 임시 파일 12개를 생성·재개방했고, 같은 계획을 다시 실행해 12개 모두 재사용했다. 회귀 배치는 기존 파일 재개방의 현재 조합·단계 표시, 누락 경로 순회 중 취소, `ReadBack`·`Manifest` 진입 시 취소, 쓰기·발행 경합과 파일 보존을 검증한다.

Phase 3.2는 같은 S100 여섯 요청을 네 조합으로 발행·재개방해 Canonical 해시와 논리 건수를 대조했다. LiteDB Relational 헤더의 추가 스칼라·중첩 문서와 필수 필드를 문서·배열로 바꾼 파일이 재개방에서 거부되는지도 확인했다. Phase 3.1 회귀는 기존 세 조합의 S100과 SQLite Document의 실수 언더플로를, Phase 3 회귀는 기존 두 조합의 S100 파일 12개와 S10K/C2/FixedV1을 검증한다. S100K 부하와 전체 144개 검증은 Phase 3.7 범위다.

Phase 3.7의 `Regression` 배치는 출력·환경별 증적 분리, 동일 파일의 쓰기 증적 재사용, 취소·OOM 안전 중단 및 기존 발행 경로 보호를 검증했다. S100/C2/FixedV1의 여섯 조합에서 HP·좌표·인벤토리 변경과 강제 실패 후 롤백도 통과했다. 실제 전수 발행 및 읽기 전용 검증의 진행 상태는 §19의 Phase 3.7에 기록한다.

| 배치 진입점 | 통과 | 실패 | 종료 코드 |
| - | -: | -: | -: |
| `ResearchDataPhase37Validation.RunPhase37` (`Regression`) | 58 | 0 | 0 |
| `ResearchDataPhase36Validation.RunPhase36` | 86 | 0 | 0 |
| `ResearchDataPhase35Validation.RunPhase35` | 183 | 0 | 0 |
| `ResearchDataPhase34Validation.RunPhase34` | 166 | 0 | 0 |
| `ResearchDataPhase33Validation.RunPhase33` | 105 | 0 | 0 |
| `ResearchDataPhase32Validation.RunPhase32` | 143 | 0 | 0 |
| `ResearchDataPhase31Validation.RunPhase31` | 152 | 0 | 0 |
| `ResearchDataPhase3Validation.RunPhase3` | 253 | 0 | 0 |
| `ResearchDataPhase2Validation.RunPhase2` | 177 | 0 | 0 |
| `ResearchDataValidation.RunPhase1` | 133 | 0 | 0 |

Phase 3·3.1·3.2·3.4의 통과 수는 Sparse 저장 조합의 지원 범위를 갱신한 배치를 기준으로 한다.

```text
Unity -batchmode -nographics -projectPath "<임시 프로젝트>" -executeMethod ResearchDataPhase37Validation.RunPhase37 -sme37Mode VerifyOnly -sme37OutputRoot "<원본 프로젝트>/Assets/StreamingAssets" -sme37ReportRoot "<별도 보고 경로>" -logFile "<Phase 3.7 로그>"
Unity -batchmode -nographics -projectPath "<임시 프로젝트>" -executeMethod ResearchDataPhase36Validation.RunPhase36 -logFile "<Phase 3.6 로그>"
Unity -batchmode -nographics -projectPath "<임시 프로젝트>" -executeMethod ResearchDataPhase35Validation.RunPhase35 -logFile "<Phase 3.5 로그>"
Unity -batchmode -nographics -projectPath "<임시 프로젝트>" -executeMethod ResearchDataPhase34Validation.RunPhase34 -logFile "<Phase 3.4 로그>"
Unity -batchmode -nographics -projectPath "<임시 프로젝트>" -executeMethod ResearchDataPhase33Validation.RunPhase33 -logFile "<Phase 3.3 로그>"
Unity -batchmode -nographics -projectPath "<임시 프로젝트>" -executeMethod ResearchDataPhase32Validation.RunPhase32 -logFile "<Phase 3.2 로그>"
Unity -batchmode -nographics -projectPath "<임시 프로젝트>" -executeMethod ResearchDataPhase31Validation.RunPhase31 -logFile "<Phase 3.1 로그>"
Unity -batchmode -nographics -projectPath "<임시 프로젝트>" -executeMethod ResearchDataPhase3Validation.RunPhase3 -logFile "<Phase 3 로그>"
Unity -batchmode -nographics -projectPath "<임시 프로젝트>" -executeMethod ResearchDataPhase2Validation.RunPhase2 -logFile "<Phase 2 로그>"
Unity -batchmode -nographics -projectPath "<임시 프로젝트>" -executeMethod ResearchDataValidation.RunPhase1 -logFile "<Phase 1 로그>"
```

### 연구 A·B·C 집중 검증 배치

`<입력 루트>`는 `V2/`와 기존 V1 포맷별 폴더를 포함한 StreamingAssets 루트다. 아래 예시는 Unity Editor의 소규모 검증용 실행이다. 보고 경로는 입력 및 Assets 밖의 독립 경로를 사용하며, 기존 발행 DB는 읽기 전용 또는 격리 복제본에서 사용한다.

```text
Unity -batchmode -nographics -projectPath "<임시 프로젝트>" -executeMethod ResearchBPhase4Validation.RunPhase4 -sme4InputRoot "<입력 루트>" -sme4ReportRoot "<보고 경로>" -sme4Scales S100,S1K -sme4Complexities C3_High -sme4Ops H07,H09 -sme4Warmup 16 -sme4Measure 32 -sme4Batch 16 -logFile "<Phase 4 로그>"
Unity -batchmode -nographics -projectPath "<임시 프로젝트>" -executeMethod ResearchBPhase5Validation.RunPhase5 -sme5InputRoot "<입력 루트>" -sme5ReportRoot "<보고 경로>" -sme5Mode Verify -sme5Scales S100,S1K -sme5Complexities C3_High -sme5Ops C01,C02,C10,Mixed -sme5MixedWarmup 4 -sme5MixedMeasure 12 -sme5CommandsPerTick 100 -sme5ActiveEntities 64 -logFile "<Phase 5 로그>"
Unity -batchmode -nographics -projectPath "<임시 프로젝트>" -executeMethod ResearchCPhase6Validation.RunPhase6 -sme6InputRoot "<입력 루트>" -sme6ReportRoot "<보고 경로>" -sme6Mode Verify -sme6Scales S100,S1K -sme6Complexities C3_High -sme6Engines Collection,OptimizedCollection,SQLiteNative/Relational,LiteDB/Document -sme6Cases R01,R08 -sme6Depths 2 -sme6Turns 3 -sme6CommandsPerTurn 4 -sme6BudgetSeconds 600 -logFile "<Phase 6 로그>"
Unity -batchmode -nographics -projectPath "<임시 프로젝트>" -executeMethod ResearchAPhase7Validation.RunPhase7 -sme7InputRoot "<입력 루트>" -sme7ReportRoot "<보고 경로>" -sme7Mode Both -sme7Scales S100,S1K -sme7Complexities C3_High -sme7Engines SQLiteNative/Relational,LiteDB/Relational -sme7Cases A-01,A-08 -sme7QueryWarmup 0 -sme7QueryMeasure 2 -sme7BulkWarmup 0 -sme7BulkMeasure 2 -sme7BudgetSeconds 75 -logFile "<Phase 7 로그>"
```

| 진입점 및 구현 | 선택 실행 |
| --- | --- |
| [Phase 4](../Assets/01.Scripts/Editor/ResearchBPhase4Validation.cs) | `-sme4Ops` 및 반복·배치 크기 제한 |
| [Phase 5](../Assets/01.Scripts/Editor/ResearchBPhase5Validation.cs) | `-sme5Mode Verify/Measure/Both/Regression`, `-sme5Ops`, `-sme5Engines`, `-sme5Shapes`, Cold·Mixed 반복 수 |
| [Phase 6](../Assets/01.Scripts/Editor/ResearchCPhase6Validation.cs) | `-sme6Cases`에 `HistorySave` 등 저장 검증 선택, `-sme6Strategies`, `-sme6Depths`, `-sme6UndoRedoCycles`, `-sme6Smoke`, `-sme6BudgetSeconds`. 정식 Measure 실행기는 후속 범위 |
| [Phase 7](../Assets/01.Scripts/Editor/ResearchAPhase7Validation.cs) | `-sme7Mode Verify/Measure/Both/Regression`, `-sme7Version V1/V2/Both`, `-sme7V1Root`, `-sme7V1Complexities`, `-sme7Engines`, `-sme7Shapes`, `-sme7Cases`, 반복 수 및 시간 예산 |

실제 측정 환경·실행 명령·통과 수와 미실행 범위는 §19의 Phase별 기록을 참조한다. 초기 설계 검증용 프로토타입과 기존 측정값은 [A·B·C 연구 설계 검증 보고서](RESEARCH_ABC_EXPERIMENT_REPORT.md)에 이력으로 보존한다.

# 17. 데이터셋 명명 및 저장 규칙

## 17.1 기존 데이터셋 보호

기존 V1 데이터셋은 신규 데이터셋으로 덮어쓰지 않는다.

신규 데이터셋은 SchemaVersion을 포함하여 구분한다.

## 17.2 명명 규칙

```text
GameData_V2_[Scale]_[Complexity]_[Shape]
```

예시:

```text
GameData_V2_S10K_C2_Mid_Relational.db

GameData_V2_S10K_C2_Mid_Document.db
```

## 17.3 저장 경로

```text
<StreamingAssets 또는 테스트 출력 루트>/V2/<Format>/<Shape>/<RuntimeScale>/<DatasetId>/
  GameData_V2_<RuntimeScale>_<Complexity>_<Shape>.db
  GameData_V2_<RuntimeScale>_<Complexity>_<Shape>.manifest.json
```

쓰기와 재개방 검증은 최종 디렉터리의 형제 staging 디렉터리에서 진행한다. DB와 JSON Manifest를 묶어 최종 이름으로 이동하고, 발행물도 다시 열어 검증한다. 빌더는 경로가 이미 있으면 충돌로 종료하고 기존 파일을 보존한다. 발행물은 DB 본체와 Manifest로 구성된다. Unity가 가져올 때 생성한 두 파일의 `.meta`는 재개방 검증에서 허용한다.

Unity의 **Tools → Benchmark Data Generator V2...**에서 포맷·Shape·Scale·Complexity·인벤토리 분포를 다중 선택하고 시드를 지정한다. SQLite와 LiteDB의 Relational·Document·Sparse를 `Assets/StreamingAssets/V2`에 생성할 수 있다. 같은 요청의 결과가 이미 있으면 파일을 재개방하고 새 Canonical 결과의 해시와 대조해 재사용 여부를 결정한다. 기존 **Tools → Benchmark Data Generator...**는 V1 생성에 사용한다.

### 17.3.1 생성 매트릭스 및 도구 확장 (Phase 3.6)

| 축 | 선택값 |
| - | - |
| Format | SQLite, LiteDB |
| Shape | Relational, Document, Sparse |
| Scale | S100, S1K, S10K, S100K |
| Complexity | C1_Low, C2_Mid, C3_High |
| Distribution | FixedV1, WeightedV1 |
| DataSeed | 기본 42, 사용자 지정 가능 |

시드 하나당 24개 논리 요청과 요청별 여섯 저장 조합으로 총 144개 경로를 계획한다. Scale당 36개, 포맷당 72개, 분포당 72개다. SQLite Native와 ORM은 같은 SQLite 파일을 공유하며 하나의 물리 조합으로 센다. 기존 파일명과 발행 경로는 §17.3.2의 재사용 규칙을 따른다.

- `Generate Selected`는 선택한 조합을 실행하고, `Generate All`은 현재 시드의 모든 축을 사용하며 선택을 보존한다. `Verify Existing`은 선택한 파일만 읽기 전용으로 검증하고 누락 경로는 기록한다. 같은 논리 요청의 Canonical 데이터는 한 번 생성해 해당 저장 조합에 전달한다. 기존 파일을 재개방하는 동안 현재 조합과 단계, 완료 수를 표시한다. [V2 Editor](../Assets/01.Scripts/Builder/Editor/V2DBGenerator.cs) · [계획 및 실행기](../Assets/01.Scripts/Builder/Editor/V2DatasetRunner.cs)
- 메뉴의 진행 수에는 완료 처리한 누락·충돌·실패도 포함된다. 생성 실행의 성공 발행·재사용 수는 `Created`와 `Reused`의 합계로 기록한다. `Verified`는 검증 전용 실행의 성공 상태다.
- 취소는 누락 경로를 순회하는 중에도 다음 항목에서 반영된다. 발행 전 `ReadBack`·`Manifest` 단계에서는 토큰을 확인하고 후속 작업 전에 멈춘다. 이미 시작된 읽기 호출은 끝난 뒤 취소를 확인한다. 앞서 발행한 묶음과 기존 파일을 보존하고 현재 쓰기의 staging을 정리한다. 취소한 항목과 미시작 항목은 별도로 기록한다.
- 144개 전수 실행과 검증은 Phase 3.7에서 수행한다. `Assets/StreamingAssets`는 Git에서 제외돼 있어 브랜치 병합으로 발행물이 전달되지 않는다. 검증이 끝난 생성물의 상시 보관 위치는 별도로 결정한다. [Git 제외 규칙](../.gitignore)

### 17.3.2 기존 V2 저장 스키마와 발행물 재사용

- SQLite와 LiteDB의 Relational·Document·Sparse는 각 `StorageSchemaVersion=1`의 물리 스키마·파일명·경로를 사용한다. 같은 논리 요청의 DatasetId와 Canonical State Hash는 포맷·Shape 간에 공유한다.
- 발행된 DB·Manifest는 같은 Format, Shape, DatasetId, 저장 스키마 버전일 때 새 읽기 전용 연결로 다시 연다. §16의 물리·논리 검증을 통과하고 새 Canonical 결과의 해시와 일치하면 재사용한다. 검증 실패나 경로 충돌은 보고하고 기존 파일을 보존한다.
- 호환되지 않는 물리 변경이 필요하면 해당 Format × Shape의 `StorageSchemaVersion`을 올리고 새 버전의 경로를 함께 확정한다. 기존 버전의 발행물과 경로는 보존한다. 같은 Canonical 입력을 표현하는 물리 변경에서는 DatasetId와 Canonical State Hash를 유지한다.

## 17.4 Dataset Manifest

| 구분 | 기록 내용 |
| - | - |
| 논리 요청 | `DatasetId`, `SchemaVersion=2`, `GeneratorVersion=1`, `DataSeed`, `RuntimeScale`, `RuntimeEntityCount`, `MasterScale`, `Complexity`, `DistributionProfile` |
| 논리 결과 | `LogicalRecordCounts`, `DistributionSummary`, `CanonicalStateHash`, `CanonicalHashFormatVersion=1` |
| 물리 결과 | `Shape`, `Format`, `StorageSchemaVersion`, `PhysicalRecordCounts`, `DataSourceSize`. 현재 여섯 조합의 저장 스키마 버전은 `1`이다. 논리 Manifest에서는 물리 필드를 비워 둔다. |

`DatasetId`는 `v2-`에 요청의 SHA-256 소문자 hex 64자리를 붙인다. 입력은 순서대로 도메인 태그 `SQLiteMemoryEngine.DatasetId.V1`, 논리 스키마·생성기 버전, MasterProfile, Entity 수, Complexity, DataSeed, DistributionProfile이다. 숫자·문자열은 §16.3의 형식으로 기록한다. 서로 다른 포맷·Shape의 같은 논리 요청은 같은 DatasetId를 가진다. 상태 해시는 요청 ID와 독립적으로 실제 Master·Runtime 필드를 검증한다.

발행 시 논리 Manifest의 요청과 모델별 건수·분포를 실제 Canonical 결과와 대조한다. 재개방 시 Manifest 요청에서 DatasetId를 다시 계산하고, 내부 헤더와 외부 Manifest의 식별자·버전·해시·포맷/Shape를 대조한다. 복원 데이터의 Entity 수·초기 PRNG 상태·분포가 요청 및 Manifest와 맞아야 한다. `PhysicalRecordCounts`는 SQLite 테이블별 행 또는 LiteDB 컬렉션별 문서에 내부 헤더 한 건을 포함한다. Document의 중첩 배열 원소는 논리 건수에서 센다. `DataSourceSize`는 DB 본체의 바이트 수다. [Manifest 모델](../Assets/01.Scripts/Builder/DatasetManifest.cs) · [발행·재개방 검증](../Assets/01.Scripts/Builder/V2DatasetBuilder.cs)

Seed 42의 S100/`FixedV1`에서 확인한 물리 합계는 다음과 같다. SQLite와 LiteDB의 Document는 Entity 100건과 WorldState 한 건을 유지하며, 하위 상태는 Entity 문서에 포함된다.

| Complexity | SQLite Relational 물리 행 | SQLite Document 물리 행 | SQLite Sparse 물리 행 | LiteDB Relational 물리 문서 | LiteDB Document 물리 문서 | LiteDB Sparse 물리 문서 |
| - | -: | -: | -: | -: | -: | -: |
| C1 | 5,802 | 5,702 | 5,802 | 5,802 | 5,702 | 5,802 |
| C2 | 15,402 | 13,602 | 15,402 | 15,402 | 13,602 | 15,402 |
| C3 | 23,652 | 19,902 | 23,652 | 23,652 | 19,902 | 22,852 |

# 18. 프로젝트 구조

| 현재 경로 | 역할 |
| - | - |
| `Assets/01.Scripts/Data/Canonical/` | Master·Runtime 모델, CanonicalDataSet, 상태 불변 조건, 상태 해시 |
| `Assets/01.Scripts/Data/Mapping/` | RelationalMapper, DocumentMapper, SqliteDocumentMapper, LiteDbRelationalMapper, SparseMapper, LiteDbSparseMapper와 역변환 |
| `Assets/01.Scripts/Builder/` | CanonicalDataSpec, CanonicalDataGenerator, DatasetManifest, V2DatasetBuilder |
| `Assets/01.Scripts/Builder/Editor/` | V2 생성 메뉴, 조합 계획, 생성·재개방 실행기 |
| `Assets/01.Scripts/Builder/FormatBuilder/` | SQLite·LiteDB의 Relational·Document·Sparse 및 기존 V1 포맷 Builder |
| `Assets/01.Scripts/Editor/` | §16.5의 Phase 1·2·3·3.1·3.2·3.3·3.4·3.5·3.6·3.7 배치 검증 |
| `Assets/01.Scripts/Query/`, `Assets/01.Scripts/Bulk Loading/` | 기존 A안의 조회·로드·측정 |

Phase 3.7에서 생성 도구를 사용해 여섯 저장 조합의 전수 검증을 진행한다. 이후 Workload와 B/C 런타임 세션, 벤치마크를 새 파일로 추가한다. 기존 구조와 호출 경계를 재사용하고 Unity의 `.meta` 및 GUID 참조를 보존한다.

# 19. 단계별 구현 계획

## Phase 0~3.6 — 완료한 데이터 기반

| Phase | 확정 내용 |
| - | - |
| 0 | V1 데이터·생성 경로와 기존 A안 조회·로드 경로를 유지하며 V2를 별도 경로에 추가한다. A안 연동에서 다룰 검증 항목은 §14에 기록한다. |
| 1 | Master·Runtime Canonical 모델, C1~C3 누적 복잡도, 키·불변 조건 및 수동 fixture를 구현했다. |
| 2 | 결정론적 데이터 생성기, Scale·분포 프로파일, 논리 Manifest 및 상태 해시를 구현했다. |
| 3 | SQLite Relational·LiteDB Document 저장과 실제 파일 재개방을 구현했다. Manifest 요청, 논리·물리 건수 및 상태 해시를 대조하며 SQLite 물리 제약도 검증한다. |
| 3.1 | SQLite Document 저장과 재개방, SQLite JSON 경로 조회, 실수 언더플로 거부를 구현했다. S100 여섯 요청에서 세 저장 조합의 Canonical 해시와 논리 건수를 대조한다. |
| 3.2 | LiteDB Relational 저장과 재개방을 구현했다. 모델별 컬렉션, 단일·복합 키, 참조 무결성 및 헤더의 필드 집합·BSON 타입을 검증한다. S100 여섯 요청에서 네 저장 조합의 Canonical 해시와 논리 건수를 대조한다. |
| 3.3 | Sparse 메모리 매핑을 구현했다. 필수·가변 속성과 타입을 보존하고, 누락과 0·`false`를 구분하며 활성 `null`을 거부한다. S100 여섯 요청의 Canonical 왕복과 관계형 스키마 격리를 검증한다. |
| 3.4 | SQLite Sparse의 Typed EAV 저장과 실제 파일 재개방을 구현했다. S100 여섯 요청의 Canonical 해시, 모델별 논리·물리 건수, 키·타입·NULL 제약 및 Relational 스키마 격리를 검증한다. |
| 3.5 | LiteDB Sparse의 동적 BSON 필드 저장과 실제 파일 재개방을 구현했다. S100 여섯 요청의 Canonical 해시·건수를 대조하고 BSON 키·타입·참조 무결성과 원시 중복 필드 거부를 검증한다. |
| 3.6 | V2 생성 도구에서 144개 조합 계획과 선택 생성·전체 생성·검증 전용 실행을 구현했다. 12개 S100 파일에서 발행·재개방·재사용과 진행률·취소·충돌 보호를 검증한다. |

완료된 단계의 배치 진입점은 §16.5에 있다. 기존 검증 결과는 보존하며 다음 확장 단계의 성공으로 간주하지 않는다.

## Phase 3.7 — 전체 데이터셋 검증 및 스키마 확정 (P0, 전수 검증 미완료)

### 2026-12-18 발행 및 재개방 결과

Unity V2 생성 메뉴에서 Seed 42의 전체 계획 144개를 실행하고 S100K에서 취소했다. 메뉴 결과는 신규 109개, 재사용 24개, 취소 1개, 미시작 10개다. `Assets/StreamingAssets/V2`의 최종 경로에는 DB·Manifest 묶음 133개가 있고 staging 디렉터리는 남아 있지 않았다.

| Scale | 발행 | 재개방 통과 | 미발행 |
| --- | ---: | ---: | ---: |
| S100 | 36 | 36 | 0 |
| S1K | 36 | 36 | 0 |
| S10K | 36 | 36 | 0 |
| S100K | 25 | 25 | 11 |
| **합계** | **133** | **133** | **11** |

Unity `6000.3.14f1`의 `VerifyOnly` 실행 `20261217T215513Z-9d1fab`에서 133개를 읽기 전용으로 열어 Canonical 해시, 모델별 논리 건수, 테이블·컬렉션별 물리 건수 및 분포가 일치함을 확인했다. 여섯 저장 조합을 갖춘 DatasetId는 22/24개다. 배치 종료 코드 1은 미발행 11개와 미완비 DatasetId 2개를 반영하며, 발행 파일의 검증 실패는 0건이다. 항목별 해시와 메모리 바이트는 증적 범위의 `items/*.json`, 집계와 누락 목록은 `summary.json`에 기록됐다.

남은 11개는 모두 S100K/C3_High다. FixedV1은 SQLite Relational 발행을 마쳤으며 SQLite Document·Sparse와 LiteDB 세 Shape가 남았다. WeightedV1은 SQLite·LiteDB의 세 Shape 전체가 남았다. 메뉴를 다시 실행할 때 S100K/C3_High와 두 분포를 선택하면 검증을 통과한 기존 묶음을 재사용한다. 같은 증적 범위에서 `VerifyOnly`를 재개할 때 `-sme37Scales S100K -sme37Complexities C3_High`로 범위를 제한할 수 있다. 이전 통과 파일은 DB·Manifest의 SHA-256이 같을 때 집계에 유지한다.

S100K 메모리 증적은 쓰기 0/36개, 재개방 25/36개다. 재개방 구간에서 이 배치가 관측한 최대값은 Working Set 4,753,915,904바이트, Private Bytes 6,832,803,840바이트다. V2 메뉴의 발행 결과에는 구간별 메모리 증적이 없다. 쓰기 증적은 별도의 격리 측정 루트에서 같은 요청으로 쓰기를 실행해 수집한다.

### Phase 3.7 검증 게이트

- Seed 42로 S100, S1K, S10K, S100K 각각에서 6개 Format × Shape 조합, C1~C3, FixedV1·WeightedV1을 전수 실행한다. Scale당 36개, 총 144개의 실제 DB·Manifest 묶음을 발행하고 재개방 검증한다. 이미 발행한 묶음은 이번 검증에서 §17.3.2의 재사용 조건을 충족하면 포함할 수 있다.
- 144개 각각에서 Manifest 요청·저장 스키마·크기·물리 건수를 확인하고, 실제 DB를 복원하여 논리 건수·참조 무결성·Canonical State Hash를 원본 Canonical 데이터와 대조한다. 같은 DatasetId를 가진 여섯 조합의 논리 결과는 모두 일치해야 한다.
- 대규모 조합은 순차 실행할 수 있다. S100K 저장·재개방에서 Unity 프로세스의 Working Set과 Private Bytes를 기본 100 ms 간격 및 구간 양 끝에서 샘플링한다. 시작·최대 관측·종료 바이트와 실제 간격·샘플 수·실행 환경을 기록하고, 각 조합의 물리 건수·파일 크기·검증 상태를 함께 남긴다. 자원 제약으로 중단하면 실패·미실행 조합을 기록하고 이어서 검증한다.
- Phase 3.7 배치는 `-sme37ReportRoot` 아래에 출력 경로·실행 환경·빌드 버전으로 구분한 증적 디렉터리를 만든다. 이전 쓰기 측정은 같은 증적 범위에서 DB와 Manifest의 SHA-256이 모두 같을 때 이어받는다. 기존 형식으로 남은 증적은 그대로 보관하고, 기존 DB는 새 범위에서 읽기 전용으로 재개방 검증할 수 있다.
- 발행 또는 검증 전용 실행 중 증적 디렉터리에 `cancel.request`를 만들거나 `-sme37CancelFile`로 지정한 파일을 만들면 다음 안전 지점에서 중단한다. 취소·OOM이 발생한 항목과 이후 미실행 항목을 기록한다. 재개 전 취소 파일을 제거한다. 기존 `StreamingAssets`와 읽기 전용 후보 경로를 발행·보고·별도 측정 위치로 사용할 수 없다.
- `-sme37Mode Regression`은 격리된 S100 fixture에서 이 보호 동작과 여섯 저장 조합의 대표 변경·롤백을 확인한다.
- S100K의 쓰기 메모리 증적은 검증된 발행물을 재사용하는 경우 별도 빈 측정 루트에서 동일 요청을 발행하여 확보한다. Canonical 생성 직전부터 반환까지, 최초 Write 진입부터 staging DB 종료 및 ReadBack 진입까지, 최종 VerifyPublished 재개방부터 검증 완료까지의 세 구간을 분리한다. 동일 PID의 구간별 샘플과 최대 관측치를 기록하며 측정용 묶음은 144개 발행 집계에 중복 포함하지 않는다.
- 재개용 [Phase 3.7 배치](../Assets/01.Scripts/Editor/ResearchDataPhase37Validation.cs)는 `-sme37Mode BuildAndVerify/VerifyOnly/Representative/Regression`, `-sme37OutputRoot`, `-sme37ReportRoot`, `-sme37CandidateRoot`, `-sme37MeasureRoot`, `-sme37CancelFile`, `-sme37Scales`, `-sme37Complexities`, `-sme37Distributions`, `-sme37Stores`, `-sme37Source`를 제공한다. 정상 원본을 후보로 사용하여 빈 격리 출력 루트에서 발행하거나, 원래 StreamingAssets를 `VerifyOnly`로 검증한다.
- 각 논리 요청의 독립 기준 Canonical 해시·논리 건수·분포를 여섯 저장 조합에 공유한다. S100K는 한 번에 한 Canonical 요청과 한 조합의 복원 상태만 유지한다. 조합 키 `(Seed, Format, Shape, Scale, Complexity, Distribution)`별 증적을 남겨 중단 이후 최초 출처와 검증 실패를 추적한다. 같은 키의 재개 기록은 현재 DB·Manifest SHA-256과 실제 최종 재개방 결과에 따라 갱신한다.
- 기존 V1 및 Phase 1~3.6 회귀 테스트, Unity 컴파일, 실패·취소·충돌 보호를 검증한다.
- 소규모 C2 데이터에서 HP 조회·변경, 좌표 갱신, 인벤토리 변경, 복합 트랜잭션 실패 복구의 대표 연산을 여섯 조합에 대해 확인한다. 이는 스키마 적합성 검증이며 B안 성능 벤치마크가 아니다. 원본 발행 파일은 변경하지 않는다.
- 144개 모두 통과하고 나머지 회귀·대표 연산 검증을 마치면, 결과를 문서화하고 개발자 확인을 거쳐 V2 스키마를 확정한다. 이때 Phase 3.7을 완료한다.

## Phase 4 — 연구 B안 Hot-Path

우선순위: P0

사용자 요청에 따라 Phase 3.7 전수 검증에 앞서 검증된 발행물로 Phase 4에 착수했다. 최초 검증은 Seed 42 S100 C1~C3/FixedV1의 여섯 저장 조합을 사용했다. S10K/C2/FixedV1은 후속 대표 측정 입력이다. 잔여 S100K 11개 발행과 메모리 증적, V2 스키마 확정은 Phase 3.7에서 추적한다.

- Collection 기준군 구현

- Optimized Collection 기준군 구현

- SQLite Native In-Memory 연동

- SQLite ORM In-Memory 연동

- LiteDB In-Memory 연동

- 여섯 Format × Shape 조합에 대한 런타임 세션 연동 및 지원 범위 기록

- Hot-Path 테스트 구현

- 공통 측정 지표 적용

### 2026-12-18 Hot-Path 구현 및 1차 배치 결과

- 구현: [Hot-Path 워크로드](../Assets/01.Scripts/ResearchB/HotPathWorkload.cs) · [세션·C# 기준군](../Assets/01.Scripts/ResearchB/HotPathSession.cs) · [SQLite Native·ORM](../Assets/01.Scripts/ResearchB/SqliteHotPathSessions.cs) · [LiteDB](../Assets/01.Scripts/ResearchB/LiteDbHotPathSessions.cs) · 배치 진입점 `ResearchBPhase4Validation.RunPhase4`.
- 비교군: Collection(Dictionary+LINQ, 기준), Optimized Collection, SQLite Native·ORM × Relational/Document/Sparse, LiteDB × Relational/Document/Sparse (아홉 DB 실행 경로, 여섯 물리 조합). SQLite는 읽기 전용 원본을 `sqlite3_backup`으로 `:memory:`에 적재하고, LiteDB는 원본 바이트를 확장 가능한 `MemoryStream`(로그도 메모리)에 둔다. 1차 배치에서 SQLite는 `(zone_id, pos_x)` 복합 인덱스, LiteDB 및 C#은 Zone 단일 보조 인덱스를 사용했다.
- 워크로드: WorkloadSeed 100, 연산별 SplitMix64 스트림. 워밍업 16·측정 128·배치 16이며, 워밍업 후 세션을 원본에서 다시 적재해 상태를 복원한다. 첫 명령들은 경계 범주를 강제한다. 생성기는 단계별로 HP와 상태 지속시간을 시뮬레이션해 HP 0과 상태 만료를 결정론적으로 만든다.
- 1차 이력 (Unity 6000.3.14f1 Editor 배치, 보고 `C:\SME4\report`, 인덱스 및 H07 수정 이전 조건):
  - S100 C1~C3 정합성: 통과 582, 실패 0. 대상은 발행물 3개와 경계 fixture 2개이며, 원본 SHA-256 전후 일치를 확인했다.
  - S10K/C2 대표 측정: 통과 121, 실패 0.
  - 모든 지원 조합의 반환값과 최종 Canonical 해시가 기준 C#과 일치했다. H08·H10의 실패 주입 롤백도 원자성 검사를 통과했다.
- 경계 fixture: RuntimeDefaultV1의 무기 1,250종은 모두 효과 링크를 가지며, FixedV1에서는 전원이 장착한다. 따라서 비장착과 효과 없는 장착 무기는 발행 데이터에 없다. 이 사례는 보고 경로 아래 정합성 전용 fixture(기존 Builder로 기록)에서 대조했다.
- 측정 제약:
  - Unity Mono에서는 `GC.GetAllocatedBytesForCurrentThread`가 0을 반환한다. 관리 할당은 `ProfilerRecorder("GC Allocated In Frame")`의 명령 호출 구간 합계로 기록했다. 이 값은 프로세스 전체 카운터라 잡음 하한을 함께 기록한다.
  - 수치는 Editor(Mono) 빠른 프로파일 값이며, 프레임 예산 점유율은 참고값이다.
- 미수행 (사용자 요청으로 생략): 영향받은 V2 전용 회귀(Phase 3.5~3.7).

### 2026-12-18 측정 조건 보완 및 회귀 검증

- 인덱스: §15.1의 `I1_Standard`에 맞춰 모든 비교군의 위치 보조 조회 구조를 Zone 단일 키로 통일했다. SQLite의 세 Shape는 세션 전용 `p4_ix_zone` 인덱스를 생성하며 Canonical 내보내기용 복제 DB에서 제거한다. 기존 V2 발행 스키마에는 변경을 적용하지 않는다.
- H07: 모든 비교군에서 해당 스킬을 조회한 후 쿨다운이 양수인 경우에만 감소·갱신한다. 0은 값 0을 반환하고 쓰기를 생략하며, 없는 키는 `NotFound`를 반환한다. SQLite Native·ORM의 Relational·Sparse는 Document와 동일한 조회 후 조건부 갱신 흐름을 사용한다.
- 회귀 검증: SQLite Native·ORM과 LiteDB의 실제 메모리 DB 인덱스 정의를 확인해 Zone 단일 보조 인덱스만 존재하는지 대조한다. C3에서는 전체 11개 비교 경로의 기존 0, 1→0, 감소 후 0 재요청, 없는 스킬 결과를 검증하고, SQLite의 `total_changes()` 차이가 각각 0, 1, 0, 0인지 확인한다. 초기 적재 검증 세션에서 실행하고 해제하므로 연산별 워밍업과 측정에는 영향을 주지 않는다.
- 검증 결과 (Unity 6000.3.14f1 Editor 배치, 종료 코드 0): 사용자 요청으로 장시간 전체 재생을 중단하고 Seed 42/FixedV1, S100·S1K/C3의 H07·H09에 집중했다. WorkloadSeed 100, 워밍업 16회, 측정 32회, 배치 16 설정에서 S100 95개, S1K 95개, 공통 환경 검사 2개로 총 192개 통과, 실패 0개였다. 각 Scale의 초기 적재 11개, 실제 인덱스 9개, H07 사례 44개, 연산 대조 22개가 모두 통과했다. SQLite Native·ORM의 각 Shape에서 위 네 가지 사례의 변경 행 수가 0, 1, 0, 0이었다. 모든 측정 연산의 반환값과 최종 Canonical 해시가 일치했다.
- 증적: `Temp/P37Check-20261218/Phase4Regression-Focused-20261218/S100-S1K/20261218T010335Z-dca40d/phase4-report.json` 및 `phase4.log`. 중단된 전체 배치 로그는 `Temp/P37Check-20261218/Phase4Regression-20261218/S100-S1K/20261218T005528Z-df3297/phase4.log`에 보존했다. 중단 전 457개 검사 통과와 결함 있는 회귀 입력 2건(ID 0이 LiteDB 복합 키 계약을 위반)을 확인했고, 존재하지 않는 양수 스킬 ID로 입력을 수정한 후 집중 회귀 배치를 통과했다.
- 보존 검증: Phase 4 착수 전과 비교하여 기존 A안 소스의 Git 차이 0건, StreamingAssets V1 1,128개 및 V2 698개 파일의 SHA-256 변경·누락 0건을 확인했다. S100·S1K의 전체 10개 연산 재배치, 경계 fixture 재실행 및 S10K 이상 수정 조건 측정은 시간 제약으로 생략했다. 1차 S10K 실측값은 수정 이전 조건의 이력으로 유지한다.

## Phase 5 — 연구 B안 Cold-Path 및 Mixed-Path

우선순위: P0

- Cold-Path 테스트 구현

- 복합 트랜잭션 구현

- 공통 Workload Trace 생성

- Mixed-Path 틱 시뮬레이션 구현

- 프레임 예산 측정

- 최종 상태 검증

### Cold-Path·Mixed-Path 구현 및 검수 보완

- 구현 진입점 `ResearchBPhase5Validation.RunPhase5`. 공통 Cold 명령(B-C01~10, Mixed HP/MP용 M01), Trace 및 PerTick 트랜잭션을 기존 11개 비교 경로에 연결했다. `ColdPathWorkload.cs`, `MixedPathWorkload.cs`, `ColdPath.Collection.cs`, `ColdPath.Optimized.cs`, `ColdPath.Sqlite.cs`, `ColdPath.LiteDb.cs`에서 실제 세션별 저장 상태를 조회·변경하고 기존 Hot-Path 및 Canonical 역변환을 재사용한다.
- C1~C3 지원 범위는 실제 세션 진입점에서도 강제하며 미지원 Cold 요청은 `Unsupported`와 무변경으로 처리한다. C1의 C09 검증 스크립트에서 C2 전용 C03/H05 요청을 제거했다.
- C02는 실제 Name 원문과 네 개의 정수 필드(ItemId, Rarity, RequiredLevel, Price)를 반환한다. 검증 결과의 문자열을 길이 및 UTF-16 코드 단위로 손실 없이 비교한다. C10은 CurrentTick Int64(결과 V2/V3 low/high) 및 CurrentTurn Int32(V4)를 반환한다.
- Cold 측정은 매 반복 원본 초기 상태로 세션을 독립 재적재하고, 준비 명령 뒤 실제 연산을 시간 측정한다. SQLite Native는 동일 측정 연결에서 필요한 SQL을 사전 실행·롤백해 statement 캐시를 준비한다. 반복별 초기/최종 Canonical 해시와 실제 측정 중 준비된 statement 수를 기록한다. Mixed에도 사전 준비·롤백을 적용하되 정상 측정 틱은 연속 상태로 유지한다. 이전의 연속 Cold 쓰기 측정치는 수정 이전 조건의 기록이다.
- C3의 임시 계약 fixture에는 FNV-1a 충돌 이름 `costarring`/`liquid`, Int32 범위를 초과한 Tick 및 Turn 7, 동일 퀘스트의 다중 보상을 구성한다. 실제 6개 저장 조합으로 쓰고 재개방해 원문 이름·월드 값, 첫 보상 지급 후 강제 실패의 해시 복원, 재시도 후 다중 보상 및 카운터, 중복 지급 차단을 확인한다. fixture는 실험 출력 경로에만 기록한다.
- 집중 회귀 프로파일은 `-sme5Mode Regression -sme5Scales S100,S1K -sme5Complexities C1_Low,C3_High`을 사용한다. C1 미지원 요청과 C3 계약 fixture를 검증하고, 독립 Cold 반복 및 Native 준비 경계에 대한 짧은 대표 측정을 수행한다. Phase 6 및 장시간 전수 배치는 이 검증 범위에서 제외한다.
- 보완 후 Unity 6000.3.14f1 격리 Editor 배치(2026-12-22, 종료 코드 0)는 S100 49개·S1K 49개, 총 **98개 통과·실패 0개**. 각 Scale의 C1 미지원 요청 및 C3 계약 fixture는 11개 경로씩 통과했다. C03 독립 반복은 7개 대표 경로에서 동일 명령 2회씩 실행해 반복별 초기 및 최종 Canonical 해시와 신규 InstanceId가 일치했고 Native의 측정 중 statement 준비 수는 0이었다. Mixed 준비 회귀는 Collection 및 SQLite Native 3 Shape에서 100명령/1틱을 실행해 결과·최종 해시 일치 및 측정 중 Native 준비 0건을 확인했다.
- 증적: `Temp/Phase5Fix-20261222/RegressionReports/20261221T181653Z-51b12d/phase5-report.json`, `phase5-report.md`, `phase5.log`, 상위 `unity.log`. 수정 전 Phase 5의 S100 `Verify` 162개, S100 `Both` 501개, 계속 진행되던 S1K/C3 `Both` 294개(각 실패 0개) 보고는 `C:\SME5\report`에 보존한다. 수정 후 전체 Cold/Mixed 성능 행렬과 Phase 4 전수 배치를 다시 측정하지 않았으며, 이전 성능값을 수정 후 조건의 실측값으로 취급하지 않는다.
- 보존 검증: Phase 5 착수 전 SHA-256 목록과 비교한 StreamingAssets V1 1,128개·V2 698개 파일의 변경·누락 0건. 기존 A안 소스 및 V2 생성기·Builder 변경 0건. 신규 Phase 5 소스의 `.meta` 파일도 Unity에서 생성됐다.

## Phase 6 — 연구 C안

우선순위: P1

- Checkpoint 모델 구현

- Transaction Rollback 구현

- Snapshot 기반 복구 구현

- 변경 이력 기반 복구 구현

- Undo/Redo 구현

- 분기 실행 검증

- 저장 및 재로드 검증

### 2026-12-22 구현 및 검수 보완

- 구현 진입점은 `ResearchCPhase6Validation.RunPhase6`이다. 기존 B안의 Hot/Cold·PerTick 트랜잭션, WorldState 및 V2 읽기 경로를 재사용하며 `ResearchC/`에 CheckpointHistory, HistoryRunner, SQLite Savepoint/Change Log/Snapshot, C# DeepCopy/Command/Delta, LiteDB Transaction/History, C 전용 PortableState/GameSave를 구성했다.
- 최초 S100/C3 검증에서 C-R04 해시 불일치 3건이 있었고 프로브에서 쓰기 연산을 제거한 후 11개 경로 모두 통과했다. 후속 전체 비교 경로 배치는 153개 통과·실패 0개, 시간 예산 초과로 미실행 16개, 당시 미구현 전략 3개 및 종료 코드 3이었다. 해당 이전 결과와 이번 집중 회귀 기록은 별개다.
- 보완 구현은 LiteDB History와 C# Command/Delta를 실제 대상 데이터의 키별 before/after 기록으로 연결하고, Command Redo는 실제 typed 명령 재실행 결과를 대조한다. 예상하지 않은 거부·미지원 결과 또는 실패한 턴의 상태·이력·Cursor를 복구하고 호출자 소유 열린 트랜잭션에서 새 턴을 거부한다. SQLite C-R01~07에서 실제 Savepoint rollback/release 경계를 사용하고 선택 필터·미실행 항목 집계도 보완했다.
- C 전용 저장의 보호된 원본 루트에 대한 쓰기 차단, 초기 해시·엔진·Shape·시드·분포·모델별 건수, 등록 파일 및 중복 JSON 필드, 체크포인트 World 메타데이터를 검증한다. SQLite native 저장은 세션 전용 인덱스를 제외한 실제 파일을 다시 읽어 Portable 상태의 전체 Canonical 해시와 대조한 뒤 발행한다. 신규 WithHistory portable 방식은 유지된 체크포인트의 typed Trace·결과 상태를 함께 보존하고 실제 복구 전략에서 재생한다.
- 빠른 집중 배치 `20261222T091354Z-7988fa`는 Unity 6000.3.14f1, Seed 42/FixedV1, S100·S1K/C3, Collection·OptimizedCollection·SQLite Native Relational·LiteDB Document에서 깊이 2, 3턴·4명령/턴으로 C-R01·C-R08, 실패 계약, Portable·Native·WithHistory 정상/손상 파일 검증을 실행했다. 총 **68개 통과·실패 0개·미실행 0개·종료 코드 0(293.15초)**. 연구 사례는 Scale별 22개 통과이며 이 중 새 LiteDB History, C# Command 및 Delta의 복구 5개 경로가 각각 통과했다. 실제 저장/재개방 SHA-256은 S100 `1432aa02619307f112a13cf2654e547e071fa18d2b42087f32b6ed7da5d9d32e`, S1K `e0446b95a7356ed69f5c6b733bcfc3ffafb72fd8a095c610625336c2020cf2fa`로 각 Scale의 4개 Portable 및 1개 SQLite Native 비교 경로에서 일치했다. 이 배치는 CSharpDeepCopy의 이전 형식 WithHistory 저장·재개방·분기도 통과했다.
- 최종 portable 이력 형식(HistoryFormatVersion=2)의 S100 집중 재개방 배치 `20261222T091948Z-02e7a5`는 **21개 통과·실패 0개·미실행 0개·종료 코드 0(121.31초)**였다. CSharpDeepCopy·Command·Delta, SQLite Snapshot·ChangeLog(Native Relational), LiteDB History(Document·Sparse)의 7개 방식/경로에서 저장된 중간 커서 해시 `1432aa02619307f112a13cf2654e547e071fa18d2b42087f32b6ed7da5d9d32e`와 실제 Undo/Redo 후 분기 해시 `8f027109afe75a7e16c9e2e6da934579e48640716a808c80ca869f3686c3c653`가 일치했다. Native DB 파일의 WorldState를 바꾼 뒤 Manifest 파일 해시·크기를 다시 계산해도 실제 논리 해시 불일치로 거부했다.
- 최신 S1K 이력 저장 대표 배치 `20261222T092252Z-fe1e2a`는 CSharpCommand/Collection 경로에서 **6개 통과·실패 0개·미실행 0개·종료 코드 0(49.78초)**였다. 저장 커서 해시 `e0446b95a7356ed69f5c6b733bcfc3ffafb72fd8a095c610625336c2020cf2fa` 및 새 세션 복구 후 분기 해시 `84cb85c8364a61352fd43910a3027079c239b5afb6d93fc85b19ecb1ec2924cf`를 독립 기준과 대조했다. 위 3개 집중 배치의 개별 검증·입력 확인 항목은 합계 95개 통과, 실패 0개였다.
- Unity 격리 프로젝트 `Temp/Phase6Codex`에서 기존 프로젝트의 정상 패키지 캐시를 사용해 UI/TestRunner 패키지 참조 오류를 회피했고, 기존 Newtonsoft 버전에서 지원하지 않는 중복 속성 검증 API는 strict reader로 대체하여 실제 Unity 컴파일에 성공했다. 증적은 `Logs/ResearchCPhase6-20261222/<RunId>/phase6-report.json`, `phase6-report.md`, `phase6.log`와 같은 로그 루트의 `phase6-quick.log`, `phase6-history-save.log`, `phase6-history-s1k.log`에 보존했다.
- 이번 집중 배치는 기존 A안·V2 생성기/Mapper/Format Builder 및 V1·V2 발행물을 수정하지 않았다. 실제 검증 입력은 배치 전후 SHA-256이 일치했다. Phase 5 보존 증적과 대조한 전체 StreamingAssets 파일 목록 1,826개(`V2.meta` 포함)는 추가·누락 0개, V1 S100·S1K 파일 660개 및 V2 S100·S1K/C3 DB·Manifest 48개 SHA-256이 일치했다. 대용량 파일 전체 해시 재계산은 이번 빠른 검증 범위에서 제외했다. 신규 파일의 .meta는 Unity가 생성한 값을 보존했다. Phase 6 전체 Scale/Shape/Complexity·HistoryDepth 행렬, Phase 4/5 전수 회귀 및 Phase 6 정식 성능 측정 실행기(`Measure`)는 미완료이며 Phase 7은 착수하지 않았다.

## Phase 7 — 연구 A안 연동

우선순위: P2

- 기존 QuerySpec 확장

- 신규 Master Data 모델 연동

- Bulk Load 수정

- QueryResult 정합성 검증

- 기존 연구 결과와 V2 결과 분리

### 구현 및 집중 검증 기록 (2026-12-22)

- `ResearchA`의 Master 명시적 스키마, 실제 조회 세션, 독립 C# 기준 구현, Master 전용 Bulk Loader를 기존 `QuerySpec`, `IQueryBenchmarkSession`, `IDataLoader<T>`, `BenchmarkRunner`에 연결했다. SQLite Native·ORM × Relational/Document/Sparse와 LiteDB × 3 Shape의 9개 경로에서 실제 SQL·JSON·BSON을 읽는다. Sparse의 Master는 기존 기본 테이블/컬렉션을 사용한다. RocksDB 및 기존 쿼리·적재는 V1 비교군으로 유지한다.
- A-01은 12개 Master 모델의 typed 불변 적재 결과를 검증한다. A-02~09는 PK(복합 키 포함), 범위, 복합 조건, 동점 정렬, 아이템 효과, 퀘스트 다중 관계, Projection, 집계를 지원한다. `MasterHashV1`은 Complexity 및 Master와 고정 빈 Runtime의 Canonical 해시에 `SQLiteMemoryEngine.MasterState.V1` 도메인 태그를 적용한다. 같은 프로파일·복잡도에서 S100·S1K의 Master 해시와 모델별 건수가 일치해야 한다.
- A-10의 6개 격리 저장 조합을 9개 엔진 경로로 재개방한다. Boolean 값 슬롯은 0/1만 허용하며 필수 BSON 타입 및 값 필드 누락, 문서 구조와 논리 키·소유자 참조 불일치, 비유한 Real, JSON 타입 태그 변조를 거부한다. 명시적 Null과 실제 누락을 독립 검증한다.
- 검수 보완에서는 보고서의 DB·Manifest SHA-256 키를 전체 경로로 기록해 포맷 간 동일 파일명 충돌을 해소했다. V2 쿼리 측정 반복의 실제 결과와 A-01 반복 적재 해시를 각각 검증한다. 알 수 없는 엔진·Shape 충돌을 거부하고, 배치 예산을 넘긴 조합과 케이스를 `NotStarted` 또는 `Timeout`으로 기록하여 성공 집계에서 제외한다. 결과 파일의 실패 상태도 Markdown에 표시한다.
- 배치 진입점은 `ResearchAPhase7Validation.RunPhase7`이다. `-sme7InputRoot`, `-sme7ReportRoot`, `-sme7Mode Verify|Measure|Both|Regression`, `-sme7Version V1|V2|Both`, `-sme7Scales`, `-sme7Complexities`, `-sme7Engines`, `-sme7Shapes`, `-sme7Cases`, `-sme7QueryWarmup`, `-sme7QueryMeasure`, `-sme7BulkWarmup`, `-sme7BulkMeasure`, `-sme7BudgetSeconds`로 집중 실행 가능하다. V1은 `-sme7V1Root`와 `-sme7V1Complexities`를 받으며 격리 복제본에서 회귀를 검증한다. 실행별 `phase7-report.json`, `phase7-report.md`, `phase7.log`를 보호된 발행 루트 밖에 기록한다.
- Claude Code 초기 S100/C3 대표 Verify 배치 `20261222T100416Z-fb58b7`은 115개 통과, 실패 0개, 미지원 3개였다. 이후 전체 9개 경로 배치 `20261222T100500Z-75397d`는 A-01~09의 엔진별 31개 사례가 모두 통과했지만 동일 파일명 해시 키 충돌로 보고서 생성에 실패했다. `20261222T101126Z-8c4412` 재실행도 같은 충돌로 실패했다. 전체 경로를 유지하는 SHA-256 증적 규칙으로 수정했다.
- Claude Code 후속 배치 `20261222T101836Z-f4616e`는 S100/C1~C3의 9개 엔진/Shape 경로를 실행하여 720개 통과, 실패 0개, 미지원 54개, 미실행·누락 0개, 종료 코드 0(573.1초)으로 보고서 저장까지 완료했다. C1/C2/C3의 Master는 각각 5,600/13,500/19,800건이고, 각 Complexity의 DB·Manifest 12개에 대한 SHA-256 증적을 기록했다. 이 배치의 측정 증적은 최종 반복별 오답 검증 보완 이전 실행으로 보존한다. 해당 보고서와 로그를 `Logs/ResearchAPhase7-20261222/Claude-20261222T101836Z-f4616e/`에 복사했다.
- Unity 6000.3.14f1의 격리 Editor 프로젝트 `Temp/Phase6Codex`에서 보완 회귀 `20261222T102248Z-9a50ef`는 24개 통과, 실패 0개, 종료 코드 0(2.9초)이다. 동일 파일명 보고서 직렬화, 잘못된 엔진 선택·Shape 충돌, 두 번째 실제 측정 반복의 오답 배제, A-10 9개 비교 경로 및 SQLite·LiteDB 손상 파일 회귀가 통과했다.
- S100/C3 전체 Verify `20261222T102356Z-4c74f9`는 통과 181개, 실패 0개, 미실행 125개, 종료 코드 3(102.2초)으로 100초 예산에서 중단했다. 6개 저장 조합 DB·Manifest 12개에 대한 해시 증적이 최종 JSON에 저장됐다. 이 결과는 예산 제한 및 부분 정합성 증적이다.
- S100·S1K/C3 집중 Measure `20261222T102558Z-22d974`는 SQLite Native/ORM Relational 및 LiteDB Document의 A-01·A-08·A-09 검증과 측정에서 45개 통과, 실패·미실행 0개, 종료 코드 0(45.5초)이다. 워밍업 0회, 측정 2회로 축소했으며 18개 측정 항목이 유효했다. 두 Scale의 Master는 각각 19,800건, MasterHashV1 `9f8cd4306921f09b77eaec5452654f695d7c7328dd6651fd35bb54210176d361`로 일치했다.
- V1 S100·S1K/C2 Relational 회귀 `20261222T102725Z-72069c`는 Case A~D의 4개 엔진 32개 쿼리, 등록 Bulk Load 6개와 원본 보존 확인 1개로 총 39개 통과, 실패 0개, 종료 코드 0이었다. 기존 Registry의 SQLite Native Bulk Load 미등록 2개는 미지원으로 기록했다. 실제 입력 원본 70개 파일의 전후 SHA-256이 일치했다.
- 최종 소스의 집중 Both 배치 `20261222T102832Z-fba6b0`는 S100·S1K/C3 SQLite Native Relational·LiteDB Relational의 A-01·A-08 및 공통 회귀에서 39개 통과, 실패·미실행 0개, 종료 코드 0(33.7초)을 기록했다. 동일한 파일명의 DB·Manifest 4개씩을 각 Scale별 전체 경로로 구분했다. 측정 2회씩의 Bulk 결과 해시 및 실제 조회 결과 검증, 동일 Master 지문이 일치했다.
- 최종 강제 예산 회귀 `20261222T102926Z-0152c3`는 0.001초 제한에서 회귀 14개, S100·S1K 각각 데이터 확인 2개와 요청 케이스 4개로 총 26개를 `NotStarted`로 기록했다. 실행 성공·실패·누락은 모두 0개, 예상 종료 코드 3이었다. 미실행 입력은 해시 검증 `Skipped`로 표시하며 보고서 자체는 정상 생성됐다.
- 보존 검증은 착수 전후 `preservation-before.csv`와 `preservation-after.csv`의 전체 StreamingAssets 1,826개 경로·크기·수정시각 및 S100·S1K 파일 1,020개(V1 660개, V2 360개)의 SHA-256을 비교해 변경·누락 0개를 확인했다. 기존 V1 Query Engine·Bulk Load 등록 및 RocksDB 코드, V2 Canonical 생성기/Mapper/Builder, 연구 B/C 소스는 그대로 유지했다. 기존 공용 진입점에는 V2 계획·엄격 비교 및 선택적 반복 결과 검증 기능과 검증 실패 로그 판정만 필요한 범위로 확장했다. 대용량 발행 파일의 전체 SHA-256 재계산은 생략했다.
- 위 Codex 배치의 증적은 `Logs/ResearchAPhase7-20261222/<RunId>/` 및 해당 로그 루트의 Unity 배치 로그에 보존한다. Phase 7의 연동 구현과 집중 회귀 검증을 완료했다. S1K 전체 비교 경로, S10K/S100K, 전체 Scale·Complexity·Distribution 성능 행렬과 논문용 최종 측정은 후속 실험 범위에 있다. Phase 3.7의 남은 발행물, Phase 6 정식 성능 행렬 및 Phase 8 계획은 유지한다.

## Phase 8 — 최종 통합 실험 환경 구축 및 연구 검증

Phase 0~7의 구현·검증 기록을 기준으로 Phase 8은 별도의 후속 개발 브랜치에서 구현·대표 검증을 완료했다(2026-12-22). 아래 8.1~8.6은 연구 환경의 설계 목표이며, 실제 제공 범위와 검증 상태는 마지막 구현·검증 기록을 따른다.

Phase 6의 상태 저장·복구와 Phase 7의 Master Data 연동이 완료된 후 A·B·C안 전체를 동일한 Unity 환경에서 직접 체험하고 정량적으로 비교할 수 있는 최종 연구용 애플리케이션을 구축한다. 자동 검증, 실제 게임 플레이, DB 상태 관찰, Standalone 빌드 검증 및 보고서·논문용 결과 추출을 하나의 연구 흐름으로 연결한다.

현재 [ResearchSandbox.unity](../Assets/00.Scenes/ResearchSandbox.unity)는 S100·S1K 기반 임시 수동 실험 씬이다. Unity Editor에서 대표 버튼 동작과 SQLite·LiteDB 롤백 해시를 확인했으며 이 씬은 Phase 8 구현 이전의 기록이며, 최종 게임 플레이 씬·모니터링·Standalone 빌드는 `ResearchExperiment.unity`와 아래 Phase 8 구현·검증 기록에 있다. Phase 8에서는 검증된 세션·연산·UI 연결을 최대한 재사용한다.

### Phase 8.1 — 게임 상황 기반 공통 샌드박스

Unity Editor에서 직접 편집할 수 있는 씬, Prefab, UI를 구성한다. 모든 연구안은 공통 데이터셋 선택, 엔진 선택, 실험 초기화, 시나리오 선택 및 결과 확인 기능을 사용한다. 사용자는 직접 플레이하거나 결정론적인 시나리오를 자동 재생할 수 있다.

| 게임 상황 | 연결 연구 | 확인 항목 |
| - | - | - |
| 게임 시작, 캐릭터·아이템·스킬 조회, 상점 및 상세 정보 | A | 전체 적재, 단건·조건·연쇄 조회, 부분 필드 추출, 실제 반환값 및 적재 비용 |
| 캐릭터 이동·범위 검색, 전투·피해 처리, HP·MP·상태이상·쿨다운 갱신 | B Hot-Path | 활성 엔티티별 상태 변화, 명령 결과, 틱 처리 및 프레임 시간 |
| 인벤토리 획득·소비, 장비 변경, 파티, 퀘스트·보상, 엔티티 생성·삭제 | B Cold-Path | 조회·복합 갱신, 관계 및 참조 무결성, 성공·거부·부분 실패 처리 |
| 이동·전투·비정기 이벤트를 동시에 실행하는 게임 루프 | B Mixed-Path | 실제 틱 단위 트랜잭션, 명령 수, 프레임 예산, 장시간 플레이에서 관측된 상태 변화 |
| 체크포인트 생성, 저장·불러오기, 피해·아이템 변경 후 복구, Undo/Redo 및 분기 | C | 복구 전후 게임 화면, Canonical State Hash, 복구 비용, 난수 및 ID 생성 상태, 분기·재실행 정합성 |

- 캐릭터·월드 표시, HP·MP, 인벤토리·장비·퀘스트 UI를 현재 엔진의 실제 반환값과 런타임 상태에 연결한다.
- 동일한 시나리오를 다른 비교군으로 재실행할 때 초기 데이터·시드·명령 순서·원자성 범위와 결과 의미를 일치시킨다. 수동 플레이는 입력과 실행 명령을 기록해 재현할 수 있게 한다.
- 기존 `HotPathSession`, Cold/Mixed 명령 및 Trace, Phase 6의 저장·복구 인터페이스, Phase 7의 Master Data 조회·적재 경로를 사용하는 공통 어댑터를 구성한다.
- 사용자가 DB 엔진을 선택하면 해당 세션이 게임 상태의 원본을 관리한다. 화면 표시를 위한 조회 결과만 활용하며 §21.3의 상태 캐시 제한을 준수한다.

### Phase 8.2 — 실시간 DB 및 성능 모니터링

플레이 중 엔진의 현재 상태와 게임에서 수행한 연산을 직접 확인할 수 있는 관찰 화면을 제공한다.

| 모니터링 영역 | 확인 정보 |
| - | - |
| 데이터 | 실제 SQLite 테이블·LiteDB 컬렉션·C# 컬렉션, 모델별 건수, 선택 Entity 및 관련 레코드, PK·복합 키, 속성·타입·값, 페이지 단위 조회 |
| 연산 | 현재 Hot/Cold/Mixed 명령, 입력과 반환값, 처리 건수, 실행 시간, SQL·DB 연산 정보 및 엔진별 지원 상태 |
| 트랜잭션·복구 | 활성 트랜잭션·세이브포인트 또는 비교군의 복구 방식, Tick·Turn, 체크포인트 및 이력, 커밋·롤백, 변경 전후 값과 해시 |
| 성능 | FPS, 프레임 및 틱 시간, 프레임 예산 점유율, 처리량, 관리 힙 할당·GC, 관리·네이티브·프로세스 메모리와 최대값 |
| 실험 진행 | 현재 연구·엔진·데이터셋·시나리오·단계, 성공·실패·Unsupported·취소 상태 및 남은 계획 |

라이브 조회는 페이지 또는 선택 레코드 단위로 수행하고 갱신 주기를 제어한다. 트랜잭션 내부 관찰과 커밋된 상태를 명확히 표시한다. 모니터링·화면 갱신·진단 SQL·해시 내보내기의 비용은 정식 벤치마크 측정 구간에서 제외하고, 실제 플레이 프레임 측정에서는 모니터링의 활성 여부와 샘플링 조건을 기록한다.

### Phase 8.3 — A·B·C 전체 통합 Benchmark Runner

연구별 기존 배치·실행기와 중복되는 측정 로직을 재사용하고, 공통 계획·실행·결과 수집 인터페이스로 연결한다. Unity UI에서 A, B, C 개별 실행과 A+B+C 일괄 실행을 선택할 수 있어야 한다. Standalone의 자동 실행 옵션과 Editor 배치 진입점도 동일한 실행 계약을 사용한다.

1. 실행 전 실험 계획을 확정한다. 연구안, 지원되는 엔진·Shape, Scale·Complexity·Distribution, 데이터·워크로드 시드, 명령 또는 시나리오 ID, 반복·워밍업 횟수, 인덱스 및 트랜잭션 프로파일, 활성 엔티티 수, C안 이력 깊이와 복구 시점을 기록한다.
2. 입력 파일·Manifest·Canonical 해시 및 비교군의 지원 범위를 확인한다. Phase 3.7의 미완료 발행·재개방 및 메모리 검증 결과를 포함해 각 연구에 필요한 입력의 상태를 집계한다.
3. 측정 전 A안의 결과 행·컬럼·타입·값, B안의 명령 결과 및 변경 후 상태, C안의 복구·Undo/Redo·분기 결과를 기준 구현과 대조한다. 내부 해시 또는 검증 실패 사유를 남긴다.
4. §15의 공통 통제 조건에 따라 초기 적재·준비·워밍업·순수 연산·트랜잭션·복구·최종 검증을 구분한다. 모든 비교군에 동일 조건을 적용하고 정합성 검증을 통과한 측정 표본을 성능 분석에 사용한다.
5. 진행률·현재 조합·소요 시간·취소를 제공한다. 조합별 결과를 완료 즉시 별도 파일에 보존하고, 중단 후 재개 시 동일 계획·입력 해시·실행 환경·코드 버전을 확인하여 유효한 완료 항목을 재사용한다.
6. 계획 대비 실제 수행 결과를 집계하고 각 항목을 Pass, Fail, Unsupported, Missing, Skipped, Timeout, Cancelled, NotStarted 상태로 남긴다. 재개·재시도 이력도 구별할 수 있어야 한다.

기본 빠른 검증 프로파일은 S100·S1K와 지원되는 필수 경계 사례를 사용한다. 최종 연구 측정 프로파일은 연구 가설에 필요한 대표 Scale·Complexity·Shape·엔진·부하를 명시적으로 선택한다. S10K·S100K의 장시간 또는 고메모리 측정은 별도 선택 실행과 취소·중단 후 재개를 지원한다. §15.5에 따라 실험 변수를 통제하며, 전체 연구 실행의 의미는 승인된 실험 계획의 모든 항목을 처리하고 집계하는 것이다. 미측정 항목과 Phase 3.7의 미완료 검증은 최종 보고서에 남긴다.

### Phase 8.4 — Unity Standalone 빌드 및 실제 검증

- 최종 실험 애플리케이션을 Unity Standalone으로 빌드하고 실제 실행 파일에서 게임 플레이, 데이터 로드, 모든 연구의 대표 정합성 검증, 통합 벤치마크, 모니터링 및 결과 파일 내보내기를 확인한다.
- Benchmarks와 Sandbox가 필요한 연구 로직은 Player에서 사용 가능한 런타임 코드로 구성하고 Editor 전용 배치·도구는 해당 로직을 호출한다. 대상 플랫폼의 DB 네이티브 플러그인, 파일 접근, StreamingAssets 로드와 복사, 쓰기 가능한 결과·저장 경로를 확인한다.
- 정식 성능 측정은 동일 Standalone 빌드 프로파일에서 수행한다. Unity 버전, 빌드 ID 또는 Git 커밋, OS, CPU, RAM, Scripting Backend, Development Build 및 Profiler 연결 여부, 스레드·GC 설정과 측정 시 화면·모니터링 환경을 기록한다.
- Editor 회귀 결과, Standalone 정밀 측정 및 실제 플레이 프레임 관측값은 각각의 실행 환경과 측정 구간을 유지한다. 서로 다른 환경 또는 조건에서 얻은 결과는 개별적으로 해석한다.

### Phase 8.5 — 연구 결과 파일 내보내기 및 보고서 생성

최종 A안·B안·C안 각각의 결과와 전체 검증 요약을 프로그램에서 한 번에 내보낼 수 있어야 한다. 사용자는 UI에서 실행 및 출력 경로를 선택할 수 있고, Standalone에서는 `Application.persistentDataPath` 등 쓰기 가능한 위치를 기본 출력 경로로 사용한다. 실행마다 고유 RunId를 부여하고 소스 및 V1·V2 발행물과 증적 경로를 분리한다.

| 산출 파일 | 내용 |
| - | - |
| `run-manifest.json` | 실행 계획, 전체 조합 ID, 연구·엔진 및 버전, 입력 DatasetId·Manifest·파일 해시, 워크로드 해시, 실험 조건, 하드웨어·소프트웨어 환경, 시작·종료 시각 |
| `verification.csv`, `verification.json` | A·B·C별 계획·실행·통과·실패·미실행 집계 및 항목별 기대값·실제값·해시·판정·실패 사유, Phase 3.7 입력 검증 상태 |
| `research-a.csv`, `research-b.csv`, `research-c.csv` | 연구별 조합·연산·프로파일의 정합성 판정 및 성능 통계, 연구 특화 지표 |
| `measurements.jsonl`, `samples.csv` | 유효한 반복 측정의 원본 표본과 샘플 조건, 측정 단위, 준비·측정·복구 단계, 검증·실패 정보 및 대응하는 실행 ID |
| `summary.csv`, `summary.json` | 전체 연구 및 집단별 결과 요약, 비교 가능한 조건의 상대 성능, 표본 수, 지원·누락·제외 사유, 전체 검증 완료 여부 |
| `report.md` | 연구 목적·가설, 실험 매트릭스, 환경·통제 조건, 전체 검증 현황, 연구별 표·그래프용 통계, 주요 결과, 한계, 재현 절차 및 원시 증적 경로를 포함한 보고서·논문용 초안 |
| `figures/` 및 `logs/` | 논문·발표에 사용할 그래프(예: SVG/PNG)와 원본 데이터 참조, 재현 로그 및 검증 실패 상세. 실제 플레이 사례의 화면 캡처와 명령 Trace도 함께 연결할 수 있다. |

CSV는 일관된 열 이름, UTF-8 인코딩, 명시적 단위 및 소수점 표기를 사용해 스프레드시트·통계 분석 도구에서 읽을 수 있게 한다. 각 원본 표본, 집계 행, 검증 행 및 그래프는 RunId·조합 ID·연산 ID로 추적 가능해야 하며 집계 통계를 내보낸 표본에서 재계산할 수 있어야 한다.

공통 출력에는 §15.4의 시간 분위수·처리량·메모리·GC·정합성 상태와 실제 반복·표본 수를 담는다. A안은 적재 시간·조회 유형별 반환 행·Projection 결과, B안은 Hot/Cold/Mixed 연산·틱·트랜잭션별 시간과 프레임 예산, C안은 체크포인트·복구·Undo/Redo·저장/재로드 시간 및 이력 깊이에 따른 메모리 비용을 함께 제공한다.

논문용 그래프는 동일한 조건에서 비교 가능한 엔진별 지연 시간·할당량·처리량, Scale/Complexity 변화, 프레임 예산 초과 및 이력 깊이별 복구 비용을 분석할 수 있도록 구성한다. 비교 기준, 단위, 표본 수와 변동성을 명시하며 지원하지 않는 지표는 측정 불가 상태와 사유를 표시한다. 검증 실패·취소·미측정 및 재시도 항목은 검증 집계에서 확인할 수 있게 한다.

### Phase 8.6 — 최종 검토 및 연구 종료

- 계획된 A·B·C 전체 검증의 결과를 확인하고 오류·실패·미완료 항목 및 측정 제외 기준을 검토한다.
- 대표 시나리오를 직접 플레이하고 동일 입력의 자동 재생 결과를 비교하며, Standalone 내보내기 파일과 Runner 집계가 일치하는지 확인한다.
- 동일 실험 조건의 엔진별 시간·메모리·GC·복구 비용과 실사용 한계를 분석한다. 연구별 결론과 통합 결론은 실제 검증 및 측정 결과를 기준으로 작성한다.
- 보고서·논문용 결과 파일과 실제 실행 빌드, 재현 조건 및 관련 로그를 보존한다. README 및 개발 문서를 최종 구현에 맞게 갱신한다.

### Phase 8 구현·검증 기록 (2026-12-22)

#### 확정 구현 계약

- 최종 실험 씬은 [ResearchExperiment.unity](../Assets/00.Scenes/ResearchExperiment.unity)이며 Inspector에 연결된 uGUI와 `EntityView` Prefab을 사용한다. 기존 MainScene과 임시 ResearchSandbox, Phase 4~7 엔진·Editor 배치 진입점을 유지한다. 통합 런타임은 `Assets/01.Scripts/ResearchIntegration/`, Editor 진입점은 `Assets/01.Scripts/Editor/ResearchPhase8*.cs`에 있다. 기존 A의 `BulkLoadRegistry`에는 실제 적재 결과를 반환하는 `TryMeasureWithData`를 추가했으며 기존 진입점과 측정 방식은 유지한다. `FlatBuffersCompiler`의 Editor 전용 코드는 Player 컴파일에서 제외한다.
- `PlaySession`은 기존 Hot/Cold/Mixed 연산 및 HistoryRunner를 사용한다. Open/Reset/Pause/Step/Play/Replay, 이동·공격·인벤토리 획득/소비·장비·퀘스트, H08/H10, 미커밋 Begin/Commit/Rollback, Undo/Redo·분기·Save/Load를 제공한다. 수동 명령은 열린 틱에서 실제로 실행하며 인벤토리 행 수는 C01의 `V0`로 표시한다. 열린 틱의 상태 해시·저장·재생 요청은 거부한다. `SME.PlayTrace.v2`는 실패 주입 위치, 명령 입력·결과, H08 배치 배열, 미커밋 경계·이력 이동·분기, 저장/불러오기 해시와 경로를 기록한다. 재생은 이력 및 저장 커서를 복원하고 명령별 결과와 최종 Canonical State Hash를 대조한다.
- Master/DB/Paths 패널은 입력·출력·저장 경로, V2 Master 실제 적재와 A-02~09 조회 및 V1 Query/Bulk 선택을 제공한다. SQLite의 실제 테이블, LiteDB의 실제 컬렉션, Collection/OptimizedCollection의 현재 런타임 데이터를 10행 페이지로 보여주며, 자동 관찰은 2Hz이고 수동 갱신도 가능하다. Tick·커밋 여부·해시·이력·명령 기록 및 FPS·FrameMs·GC·관리 힙·프로세스 Working Set/Private Usage를 표시한다. Windows 메모리 값은 `K32GetProcessMemoryInfo`에서 읽고, 정식 측정 중에는 성능 관찰을 정지한다. 페이지 읽기와 관찰 토글의 상태 해시 불변을 회귀 검증했다.
- `ExperimentPlan`/`ExperimentRunner`/`ExperimentWriter`/`ResultAuditor`는 A·B·C 단일 또는 일괄 실행의 공통 경계다. V2는 `VerifyPublished`로 발행물을 검증하고 원본 입력 해시를 기록한다. 미발행 입력은 Missing으로 남긴다. V1은 기존 `QuerySpec`·SQLite Native/ORM·LiteDB·RocksDB 조회와 벌크 로더를 격리 사본에서 사용하며 실제 벌크 적재 객체의 해시를 대조한다. `DataVersion`으로 V1/V2/Fixture를 구분한다. C-R07은 다중 퀘스트 보상 지급·롤백·중간 실패·같은 세션 재시도·중복 보상 거부를 검증하고, C-History 및 C-SaveLoad는 독립 기대 해시로 반복별 분기·저장 당시 커서 및 재개방 후 Undo/Redo/분기를 검증한다.
- `CombinationId`는 연구·DataVersion·Case·Engine·Shape·Strategy·Scale·Complexity·Distribution·Seed/WorkloadSeed·반복·이력 파라미터·Mode/Profile을 포함한 정규화 Key의 SHA-256 앞 16자다. `PlanHash`는 계획 버전·Mode/Profile·정렬된 조합 ID의 SHA-256이다. `EnvId`에는 Unity·플랫폼·CPU/RAM·빌드 속성과 런타임 어셈블리 버전 식별자를 포함한다. 상태는 Pass, Fail, Unsupported, Missing, Skipped, Timeout, Cancelled, NotStarted로 정의한다. 종료 코드는 0(통과), 1(실패), 2(입력/예외 오류), 3(Timeout·NotStarted·Missing·Cancelled 포함)이다.
- 재개는 동일 PlanHash·EnvId·정규화 DataRoot·조합 Key 및 입력 SHA-256, 봉인된 `attempt.json`/`samples.csv`의 SHA-256·헤더·건수를 확인한다. Pass/Unsupported 증적만 재사용한다. 조합별 완성 증적은 staging에서 게시하며 Windows의 일시적 파일 접근 실패는 제한된 재시도 및 개별 원자적 파일 게시로 복구하고 seal을 마지막에 노출한다. 기존 RunId·결과 경로 덮어쓰기를 거부한다.
- 출력은 `run-manifest.json`, `verification.csv/json`, `research-a/b/c.csv`, `measurements.jsonl`, `samples.csv`, `summary.csv/json`, `report.md`, `figures/`, `logs/`, `attempts/`로 구성한다. UI, Editor, Player가 공통 Writer를 사용하며 Export Results는 완료 Run의 검산된 파일 또는 커밋 상태의 Play Trace JSON을 출력한다. 각 Raw 표본의 Stopwatch ticks/frequency와 SampleId·AttemptId·CombinationId·RunId를 기록한다. UTF-8 CSV, InvariantCulture 및 명시적 단위를 사용한다. 무효·워밍업 및 실패·취소 시도의 표본은 유효 성능 집계에서 제외한다. 동일 조합의 최신 시도만 요약하고, 각 Section의 통계를 별도로 계산한다. C의 Record/Undo/Redo/Restore/Branch와 Collect/SaveWrite/Load/Hydrate/SaveLoadEndToEnd를 분리한다. 백분위는 nearest-rank(`sorted[ceil(p*n)-1]`, 범위 보정), n=0의 통계 및 n=1의 표본 표준편차는 null이며 처리량은 유효 측정 시간 합계(초)를 기준으로 계산한다. `ResultAuditor`는 Writer의 통계 코드와 독립적으로 원시 표본 및 요약·Manifest·검증 파일을 다시 읽어 대조한다. 동일 비교 조건에서 상대 성능을 계산하며 V1/V2, Editor/Player, 서로 다른 구간의 시간값을 합산하지 않는다. Mono 환경의 미지원 관리 할당량은 null과 사유를 기록한다.

#### 프로필과 재현 진입점

| 항목 | 확정 진입점 및 사용 범위 |
| - | - |
| 실험 씬 | `ResearchExperiment.unity`, Unity Editor에서 직접 편집 가능. `ResearchPhase8SceneBuilder.CreateBatch`(신규 씬 생성), `UpgradeBatch`(연구 도구 패널 추가) |
| Editor 검증 | `ResearchPhase8Validation.RunPhase8` 및 `-sme8Regression true`(자체 점검, 제어·관찰 회귀) |
| Standalone 빌드 | `ResearchPhase8Build.BuildWindows -sme8BuildRoot <빈 출력 폴더>`; Windows x64 Mono, 비개발 빌드. Unity의 RocksDB 플러그인(`Plugins/x86_64/rocksdb.dll`)을 RocksDbSharp의 NuGet 호환 탐색 위치(`Managed/runtimes/win-x64/native/rocksdb.dll`)에도 동일 SHA-256으로 배치하며 빌드 보고서에 기록한다. |
| 실행 모드 | `-sme8Mode Verify/Measure/VerifyAndMeasure`(통합 실행), `UiSmoke`(직렬화된 버튼 이벤트 기능 검증), `Play`(직접 플레이) |
| 데이터·연구 선택 | `-sme8DataVersion V1/V2/Both`, `-sme8Studies A,B,C`, `-sme8Scales`, `-sme8Complexities`, `-sme8Shapes`, `-sme8Engines`, `-sme8Strategies`, `-sme8Cases`, `-sme8Seed`, `-sme8Distribution`. 기본 데이터 시드 42, V1은 연구 A 및 V1-A~D/V1-Bulk(RocksDB 포함), B/C는 V2 기반이다. |
| 실행 프로필 및 통제 | `-sme8Profile Smoke/Quick/Coverage/Research`, `-sme8Warmup`, `-sme8Iterations`, `-sme8Depth`, `-sme8Turns`, `-sme8CommandsPerTurn`, `-sme8BudgetSeconds`, `-sme8ResumeRun`. Smoke/Quick은 S100/S1K의 대표 집중 검증, Research는 명시적 연구 조건 선택에 사용한다. UI의 Research는 선택한 Scale/Complexity를 사용한다. |
| 입력·출력 | `-sme8DataRoot <기존 StreamingAssets 루트> -sme8ReportRoot <독립 출력 경로>`. 빌드에 대규모 발행물을 포함하지 않고 외부 발행물 또는 UI Master/DB/Paths의 데이터 경로를 사용한다. |

재현 예시(격리 Unity 프로젝트 및 새 출력 폴더를 사용한다).

```powershell
Unity -batchmode -nographics -projectPath "<격리프로젝트>" -executeMethod ResearchPhase8Validation.RunPhase8 -sme8Profile Smoke -sme8Mode Verify -sme8Scales S100,S1K -sme8Studies B -sme8Engines Collection -sme8Cases H03 -sme8Regression true -sme8BudgetSeconds 45 -sme8DataRoot "<StreamingAssets>" -sme8ReportRoot "<출력>"
Unity -batchmode -nographics -projectPath "<격리프로젝트>" -executeMethod ResearchPhase8Build.BuildWindows -sme8BuildRoot "<빈 폴더>"
ResearchExperiment.exe -batchmode -nographics -sme8Mode VerifyAndMeasure -sme8Profile Research -sme8DataVersion V1 -sme8Studies A -sme8Scales S100,S1K -sme8Complexities C1_Low -sme8Shapes Relational -sme8Engines SQLiteNative,SQLiteORM,LiteDB,RocksDB -sme8Cases V1-A,V1-D,V1-Bulk -sme8Warmup 0 -sme8Iterations 1 -sme8BudgetSeconds 45 -sme8DataRoot "<StreamingAssets>" -sme8ReportRoot "<출력>"
ResearchExperiment.exe -force-d3d11 -screen-width 1920 -screen-height 1080 -screen-fullscreen 0 -sme8Mode UiSmoke -sme8DataRoot "<StreamingAssets>" -sme8ReportRoot "<출력>"
```

#### 최초 구현 검증 이력

Unity 6000.3.14f1, Windows x64 Mono, 비개발 빌드. 최초 Player의 실행 파일은 `C:/SME8/build/final/ResearchExperiment.exe`였으며 당시 격리 프로젝트 `p1proj`의 ProductName을 사용했다. 최초 증적은 `C:/SME8/final-smoke`, `final-quick`, `final-ui`, `report`(Editor), `final-logs`에 있다. 아래 기록은 후속 보완 이전의 실제 빌드·조건을 유지한다.

| 검증 | 결과 | RunId·증적 |
| - | - | - |
| Player Smoke | 76/76 Pass, 유효 표본 1,425/1,542, 독립 검산 통과, 종료 0 | `20261222T133459Z-9981bb` (PlanHash `9b43cbe387de`) |
| Player Quick(S100·S1K) | 293/293 Pass, 유효 표본 7,430/7,796, 예산 1,500s, 독립 검산 통과, 종료 0 | `20261222T133705Z-9ecff3` (PlanHash `81a113890f69`) |
| Player UI | 43/43 버튼 이벤트 회귀 통과 | `final-ui/ui-smoke-20261222T133636Z` |
| Editor C Smoke | 34/34 Pass, 유효 표본 292, 종료 0 | `20261222T135409Z-3266e9` |
| Editor A·B | 대표 검증 전부 Pass | `20261222T132441Z-51f2f0` |

최초 Quick의 C 부분은 약 644초였으며 이후 후속 검증의 지연 시간을 줄이기 위해 S100/S1K 변경 경로만 선택했다. 최초 Editor 통합 Smoke(300초 예산)는 LiteDB C-SaveLoad 1행이 미시작이었고 연구별 분리 배치에서 완료했다. 첫 Quick의 B C08 SQLiteNative 2행 실패(강제 실패 예외 전파)는 준비 단계에서 해당 예외를 처리하도록 수정했다. Phase 4~7 전체 배치 재실행은 하지 않았으며 Editor 컴파일을 확인했다.

#### 후속 검수 및 최종 집중 검증

증적 루트는 `Logs/Phase8CodexFollowup/`이다. 아래 경로는 이 루트에 대한 상대 경로다. 모든 완료 Run의 독립 검산은 통과했다.

| 검증 | 결과 | 증적 |
| - | - | - |
| Editor 회귀 | 제어·관찰 14/14, S100·S1K H03 2/2 Pass, 종료 0. 재개 3/3, 표본 값 변조 시 2/3 재사용, DataRoot/EnvId 불일치 거부, 4개 런타임 비교군 실제 Entity 페이지의 미커밋 변경·롤백·해시 일치 | `editor-regression/20261222T144331Z-622dc9` |
| S100 C 대표 측정 | Collection·SQLiteNative Relational, C-R07·C-History·C-SaveLoad 6/6 Pass, 유효 표본 68/68, 기대/최종 해시 6/6 일치, 종료 0 | `measured-c/20261222T144113Z-d36e9b` |
| V2 A·B·C(S100·S1K) | 계획 40행 중 39 Pass( A-02 4행, H08/H10 12행, C 23행), Fail 0, NotStarted 1(100초 예산 조합 경계), 종료 3. C 기대/최종 해시 23/23 일치 | `v2-retry/20261222T144534Z-1343e3` |
| V2 잔여 검증 | S1K LiteDB Document StateOnly C-SaveLoad 1/1 Pass, 저장·재개방 기대/최종 해시 일치, 종료 0 | `v2-remaining/20261222T145149Z-9cc7e8` |
| V1 A(S100·S1K, Relational C1) | SQLite Native·ORM·LiteDB·RocksDB의 V1-A/V1-D/V1-Bulk 24/24 Pass, 유효 표본 24/24, 실제 벌크 결과 해시 8/8 일치, RocksDB 6/6 Pass, 종료 0 | `v1-final/20261222T145139Z-d8f4bc` |
| Research 옵션 | S100 CSharpDeepCopy, warmup 0/measure 1, depth 1/turns 3/commands 4. 1/1 Pass, 유효 표본 8/8, 분기 해시 일치, 종료 0 | `research-custom/20261222T145204Z-279dab` |
| 최종 UI 자동 회귀(S100, 1920×1080) | 58/58 Pass, 60초 예산 내 종료 0. 실제 명령 커밋·미커밋 복구·분기·새 저장 세션·재생·H08/H10·DB 관찰·Master 적재(19,800개)/A-02(1행)·호환되지 않는 전략·입력 없음 검증 | `ui-complete/ui-smoke-20261222T145639Z/ui-smoke.json` |
| 최종 Standalone | Windows x64 Mono, 빌드 성공, 오류 0·경고 1, 118,170,359 B + RocksDB 호환 배치 6,531,584 B, BuildGuid `e1749b2e0319401383c80d8225b6b4a8` | `build-complete/build-report.json`, `build-complete/ResearchExperiment.exe` |
| 기존 발행물 보존 | 전체 1,826개 파일 경로·크기·mtime 및 SHA-256 대상 1,020개, 차이 0개 | `preservation-after-ui.json` (최종 UI 실행 후 대조) |

V2의 선택 40개 조합은 두 Run으로 모두 검증했다. 각 Run의 PlanHash·EnvId·원시 증적을 유지한다. C 이력과 저장/재개방 검증은 모든 대표 반복에서 상태 해시·분기 결과를 대조한다. 최종 UI 버튼 회귀는 Collection/CSharpDeepCopy, SQLiteNative/SQLiteSnapshot, LiteDB/LiteDbHistory, SQLiteNative/None 구성에서 수행했다.

후속 수정 과정에서 Windows staging 디렉터리 게시 오류, RocksDB의 Standalone 네이티브 탐색 경로 실패(`v1-retry/20261222T144729Z-4fdb6d`: 12 Pass·6 Fail), 숨김 Player의 포커스 대기(`ui-release`)를 발견했다. 제한된 게시 재시도·seal 최종 게시, RocksDB NuGet 호환 DLL 배치, `Application.runInBackground` 및 OS 메모리 카운터 연결로 수정했다. 실패·중간 Run과 빌드의 원본 증적은 같은 로그 루트에 보존했다. Phase 8의 기존 A/B/C 엔진 소스·Data/Builder/Query 및 V1/V2 발행물은 유지했으며, 기존 벌크 등록부에는 결과 검증용 선택 API를 추가했다. 새로운 대량 데이터셋 생성, 커밋, 병합은 하지 않았다.

#### 남은 연구 수행 범위

Phase 8의 구현과 요청된 S100·S1K 대표 기능 검증을 종료했다. S10K·S100K 및 전체 Scale·Complexity·Distribution·엔진·전략 행렬, Phase 3.7의 미발행 11개와 S100K 메모리·전수 재개방, 사람의 직접 플레이 및 해상도별 시각적 확인, 전체 관찰 비용 실측과 논문용 장기 성능 측정은 별도의 연구 수행 항목이다. 숨김 실행의 UI PNG는 동일한 검은 화면이므로 화면 검수 증적으로 사용하지 않는다. 짧은 프로파일의 작은 표본·단일 환경에서 계산된 P95/P99는 논문용 안정 추정치로 해석하지 않고, Master가 동일한 S100/S1K의 결과는 Master Scale 증가 추세로 해석하지 않는다. Phase 8 완료는 연구 환경의 구현 및 대표 검증 범위를 뜻하며 전체 논문용 연구 수행은 위 항목을 포함한다.

# 20. 구현 완료 조건

## 20.1 데이터 모델

- [ ] Master Data와 Runtime Data가 분리되어 있다.

- [ ] Canonical Model이 존재한다.

- [ ] C1\~C3가 누적 확장 구조이다.

- [ ] 모든 Shape에서 공통 논리 데이터를 보존한다.

- [ ] 참조 무결성을 검증한다.

- [ ] 동일 Seed에서 동일 데이터가 생성된다.

### 20.1.1 데이터셋 선행 완료 게이트

- [x] SQLite 및 LiteDB 각각 Relational, Document, Sparse 지원
- [x] 4개 Scale, 3개 Complexity, 2개 Distribution 지원
- [x] Seed 42 기준 144개 기본 조합 생성 기능 및 Editor 도구 확장
- [ ] Phase 3.7에서 Seed 42 기준 144개 실제 DB·Manifest 발행 또는 검증 후 재사용, 전수 재개방·Canonical State Hash 검증 통과
- [x] 격리 S100 대표 변경·트랜잭션 복구 검증
- [ ] S100K 36개 쓰기·재개방 최대 메모리 기록
- [x] 실패·취소·충돌 처리 및 V1 보존 검증
- [x] Unity 컴파일 및 Phase 3.7·3.6~1 회귀 검증
- [ ] 전체 144개 조합별 최종 검증 결과 기록
- [ ] 개발자 확인 후 스키마 확정

## 20.2 연구 B안

- [ ] 기본 비교군이 구현되어 있다.

- [ ] DB 실험군이 인메모리 상태를 사용한다.

- [ ] Hot-Path 테스트를 수행할 수 있다.

- [ ] Cold-Path 테스트를 수행할 수 있다.

- [ ] Mixed-Path 테스트를 수행할 수 있다.

- [ ] 동일한 명령 목록을 사용한다.

- [ ] 최종 상태 정합성을 검증한다.

- [ ] 틱 단위 시간 및 메모리를 측정한다.

## 20.3 연구 C안

- [ ] 미커밋 트랜잭션 롤백을 검증한다.

- [ ] 커밋된 과거 상태 복구를 검증한다.

- [ ] Snapshot 기반 복구를 검증한다.

- [ ] Undo/Redo 정합성을 검증한다.

- [ ] 복구 후 분기 실행을 검증한다.

- [ ] 난수 및 ID 생성 상태를 복구한다.

## 20.4 연구 A안

- [ ] 신규 Master Data를 조회할 수 있다.

- [ ] 기존 Bulk Load 기능을 유지한다.

- [ ] 기존 Query Benchmark 기능을 유지한다.

- [ ] 엔진별 조회 결과의 의미가 동일하다.

## 20.5 공통 품질

- [ ] Unity 컴파일 오류가 없다.

- [ ] 기존 기능에 회귀 문제가 없다.

- [ ] 테스트 결과를 기록한다.

- [ ] 실패 및 Unsupported 상태를 구분한다.

- [ ] 데이터셋 버전을 구분한다.

- [ ] 구현과 문서가 일치한다.

## 20.6 최종 통합 실험 환경 및 연구 결과

Phase 8 구현 및 대표 자동 검증 기준(2026-12-22).

- [x] A·B·C 공통 샌드박스에 대표 게임 상황의 조작 기능과 자동 재생을 연결하고 기능·해시 회귀를 확인했다.
- [x] 실제 DB·컬렉션의 상태, 명령·트랜잭션·복구, 프레임 및 메모리 관찰 기능을 제공하고 대표 라이브 페이지의 정합성을 확인했다.
- [x] 단일 연구와 A+B+C 일괄 실행을 지원하며 실험 계획·진행률·취소·재개 및 항목별 검증 상태를 기록한다.
- [x] Windows Standalone에서 S100·S1K 대표 정합성·측정·결과 내보내기와 S100 UI 버튼 이벤트 회귀가 통과했다.
- [x] 선택한 계획의 실행 및 미실행 집계가 일치하고 Phase 3.7을 포함한 미완료 검증 범위와 사유를 기록했다.
- [x] A·B·C 원시 표본·검증·성능 결과, 전체 집계·실행 환경·보고서와 그래프의 파일 추출 및 독립 검산을 확인했다.
- [x] 기존 발행물 보존을 대조하고 최종 연구 애플리케이션의 빌드·실행 및 결과 파일 재현 절차를 기록했다.

후속 연구 수행 기준.

- [ ] 사람의 직접 플레이·해상도별 시각 검수와 전체 관찰 비용 측정.
- [ ] Phase 3.7 잔여 발행·재개방 및 S100K 메모리 증적 완성.
- [ ] 논문용 전체 반복·대규모 측정과 확정된 연구 가설의 최종 결론 도출.

# 21. AI 개발 에이전트 작업 지침

## 21.1 기본 지침

본 문서는 SQLiteMemoryEngine 데이터 재설계 작업의 기준 명세서이다.

AI 개발 에이전트는 기존 프로젝트의 AGENTS.md, CLAUDE.md 및 기타 개발 규칙을 함께 준수해야 한다.

## 21.2 작업 순서

1. 기존 프로젝트를 분석한다.

2. 본 문서와 기존 구현의 차이를 확인한다.

3. 변경 영향 범위를 정리한다.

4. 현재 Phase의 구현 계획을 작성한다.

5. 필요한 최소 범위의 코드를 수정한다.

6. 컴파일 및 테스트를 수행한다.

7. 변경 결과와 남은 문제를 보고한다.

8. 다음 Phase 진행 여부를 확인한다.

## 21.3 금지 사항

- 기존 연구 A안 기능의 무단 삭제

- 기존 데이터셋의 무단 덮어쓰기

- 모든 코드를 한 번에 재작성하는 작업

- 연구 우선순위의 임의 변경

- Shape별 독립적인 논리 데이터 생성

- 정합성 검증을 생략한 성능 측정

- DB 실험군의 전체 상태 캐시를 통한 연산 우회

- 측정하지 않은 결과를 성공으로 기록

- 미실행 테스트를 통과했다고 보고

- 근거 없는 성능 최적화 결과 작성

- 불필요한 외부 패키지 추가

## 21.4 설계 변경 정책

본 문서의 클래스명과 필드명은 목표 설계이다.

기존 코드와의 호환성, 엔진 제약 및 Unity 환경에 따라 변경할 수 있다.

다만 다음 사항은 변경 전에 개발자에게 보고해야 한다.

- 연구 목적 변경

- 공통 논리 데이터 의미 변경

- 복잡도 정의 변경

- 비교 엔진 제거

- 데이터 생성 정책 변경

- 벤치마크 측정 기준 변경

- 기존 기능 제거

- 대규모 아키텍처 변경

## 21.5 작업 완료 보고 형식

각 Phase 완료 후 다음 항목을 보고한다.

```text
[Phase]

[구현 목적]

[완료된 작업]

[변경된 파일]

[재사용한 기존 기능]

[테스트 및 검증 결과]

[설계 변경 사항]

[발견된 문제]

[미완료 작업]

[다음 Phase 권장 작업]
```

## 21.6 후속 작업 인계

Phase 0~3.6에서 검증한 데이터 기반을 사용해 요청된 단계만 진행한다. Phase 3.7의 Seed 42 데이터셋 144개 전수 검증과 스키마 확정은 미완료다. Phase 4는 §19에 지정한 검증된 발행물로 착수한다. 런타임 세션은 §9의 지원 조합, §16의 정합성 검증, §17의 V2 파일 및 Manifest 계약을 기준으로 연결한다. V1과 기존 A안의 경로는 §2.3에 따라 보존한다.

---

# 최종 연구 방향

본 프로젝트의 최종 연구 주제는 다음과 같다.

**인메모리 데이터베이스 기반 게임 런타임 상태 관리 아키텍처의 실용성 및 성능 검증 연구**

연구 B안을 핵심으로 진행하고, 연구 C안을 통해 상태 저장 및 복구 측면의 활용 가능성을 검증한다.

연구 A안은 공통 데이터 아키텍처의 Master Data 관리 성능을 검증하는 보조 연구로 활용한다.

최종적으로 DB 단독 관리, 기존 컬렉션 관리 및 하이브리드 관리 방식의 적용 가능성을 비교한다.

---

# 설계 검증 상태

이 문서는 Phase 0~3.6의 구현 계약, Phase 3.7의 진행 상황, Phase 4~7의 구현·집중 검증 결과 및 Phase 8의 확정 구현 계약과 검증 증적을 기록한다. Unity Editor의 데이터 배치 결과와 실행 범위는 §16.5 및 Phase 4~7 구현 기록에 있다. 워크로드 비율, 기본 측정 횟수, 프레임 예산은 후속 벤치마크의 설정과 목표다. Phase 8은 게임 플레이 씬, 모니터링, 통합 Runner, Standalone 빌드, 결과 내보내기의 구현을 마쳤으며 S100·S1K 집중 회귀까지 통과했다. 논문용 대규모 측정과 시각 검수·직접 플레이 검토는 남아 있다. 임시 샌드박스(`ResearchSandbox.unity`)와 구분한다.
