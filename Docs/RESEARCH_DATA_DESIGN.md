# SQLiteMemoryEngine — 연구 데이터 재설계 및 구현 명세서

## 문서 정보

| 항목 | 내용 |
| - | - |
| 프로젝트 | SQLiteMemoryEngine |
| 문서 목적 | 연구용 데이터 모델 재설계 및 구현 기준 정의 |
| 데이터 스키마 버전 | V2 |
| 연구 우선순위 | B → C → A |
| 주요 개발 환경 | Unity / C# |
| 문서 상태 | 구현 전 설계 명세 |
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

B안의 핵심 기능 구현 및 검증을 최우선으로 진행한다.

C안은 B안의 데이터 모델과 런타임 연산을 재사용한다.

A안은 기존 구현을 최대한 보존하며 신규 Master Data 모델에 연동한다.

기존 연구 A안의 기능을 제거하거나 불필요하게 재작성하지 않는다.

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
          +-- Sparse Mapper
                    |
                    v
              Format Builder
                    |
                    v
             Benchmark Engine
                    |
                    v
              State Verifier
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
    public int EntityType;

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
    public int SlotType;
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
    public int State;
}
```

## 7.9 EntityRelation

```csharp
public class EntityRelation
{
    public int SourceId;
    public int TargetId;
    public int RelationType;
}
```

## 7.10 PartyMember

```csharp
public class PartyMember
{
    public int PartyId;
    public int EntityId;
    public int Role;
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

Boolean은 정수 0 또는 1로 표현할 수 있다.

가변 속성을 모두 문자열로 저장하지 않는다.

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

실제 난수 생성기의 전체 상태를 저장할 수 있도록 구현한다.

단일 RandomState 값으로 충분하지 않은 알고리즘을 사용하는 경우 필요한 상태 필드를 추가한다.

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

## 9.3 Sparse

공통 상태 및 타입별 가변 속성을 표현하는 데이터 구조이다.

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

SQLite에서는 Typed EAV 구조를 기본 후보로 사용한다.

NoSQL에서는 동적 필드 또는 Dictionary 구조를 사용한다.

Sparse의 추가 속성 역시 동일한 Canonical Dataset에서 생성한다.

Relational 및 Document에서도 동일한 추가 속성의 논리적 값을 보존해야 한다.

## 9.4 비교 정책

Shape와 DB Engine은 독립적인 실험 변수로 취급한다.

SQLite는 Relational 형태만 사용하고 LiteDB는 Document 형태만 사용하는 식으로 비교 조건을 고정하지 않는다.

동일 Shape의 엔진 간 비교와 동일 엔진의 Shape 간 비교를 구분한다.

지원하지 않는 조합은 Unsupported로 기록한다.

# 10. 데이터 규모 및 생성 규칙

## 10.1 Runtime Scale

Scale은 전체 Runtime Entity 수를 의미한다.

| Scale | 엔티티 수 |
| - | -: |
| S100 | 100 |
| S1K | 1,000 |
| S10K | 10,000 |
| S100K | 100,000 |
| S1M | 1,000,000 |

S1M은 향후 확장용으로 보류한다.

## 10.2 하위 데이터 생성 비율

| 모델 | 엔티티당 목표 평균 | C1 | C2 | C3 |
| - | -: | :-: | :-: | :-: |
| EntityState | 1 | O | O | O |
| TransformState | 1 | O | O | O |
| InventoryEntry | 12 | - | O | O |
| EquipmentState | 4 | - | O | O |
| StatusInstance | 3 | - | O | O |
| SkillState | 6 | - | - | O |
| QuestState | 3 | - | - | O |
| EntityRelation | 2 | - | - | O |
| PartyMember | 0.5 | - | - | O |
| EntityAttribute | 8 | - | - | O |

위 값은 초기 목표 평균이다.

실제 생성 결과는 데이터셋 Manifest에 기록한다.

장비 수는 소유 인벤토리 및 장착 가능 아이템 수를 초과할 수 없다.

## 10.3 예상 논리 레코드 수

| Scale | C1 | C2 | C3 |
| - | -: | -: | -: |
| S100 | 200 | 2,100 | 4,050 |
| S1K | 2,000 | 21,000 | 40,500 |
| S10K | 20,000 | 210,000 | 405,000 |
| S100K | 200,000 | 2,100,000 | 4,050,000 |

Master Data 및 WorldState는 제외한다.

실제 물리적 저장 레코드 수와는 다를 수 있다.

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

B안과 C안에서는 Master Data 규모를 기본적으로 고정한다.

A안에서는 별도의 MasterScale을 사용한다.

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

| 등급 | 생성 확률 |
| - | -: |
| Common | 50% |
| Uncommon | 25% |
| Rare | 15% |
| Epic | 8% |
| Legendary | 2% |

## 11.4 인벤토리 크기 분포

| 유형 | 비율 | 아이템 개수 |
| - | -: | -: |
| Empty | 10% | 0 |
| Small | 40% | 1\~8 |
| Normal | 40% | 9\~20 |
| Large | 9% | 21\~40 |
| Extreme | 1% | 41\~100 |

위 분포는 현실적인 크기 편차를 재현하기 위한 초기 프로파일이다.

고정 평균 프로파일과 분포 기반 프로파일을 별도로 관리한다.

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

```csharp
public class BenchmarkDataSpec
{
    public int SchemaVersion = 2;

    public int RuntimeEntityCount;
    public int MasterItemCount;

    public DataComplexity Complexity;
    public DataShape Shape;

    public int DataSeed = 42;
    public int WorkloadSeed = 100;
}
```

데이터 생성 Seed와 워크로드 생성 Seed를 분리한다.

Shape Mapper 및 Format Builder에서는 새로운 논리 데이터를 무작위로 생성하지 않는다.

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
| B-H01 | 단건 HP 조회 | C1\~C3 |
| B-H02 | 단건 HP 변경 | C1\~C3 |
| B-H03 | 좌표 변경 | C1\~C3 |
| B-H04 | 전투 스탯 Projection | C1\~C3 |
| B-H05 | 장착 무기 및 효과 조회 | C2\~C3 |
| B-H06 | 상태이상 지속시간 감소 | C2\~C3 |
| B-H07 | 스킬 쿨다운 감소 | C3 |
| B-H08 | 다중 엔티티 배치 갱신 | C1\~C3 |
| B-H09 | 범위 내 엔티티 검색 | C1\~C3 |
| B-H10 | 피해 처리 트랜잭션 | C2\~C3 |

## 12.4 Cold-Path

| ID | 테스트 | 복잡도 |
| - | - | - |
| B-C01 | 인벤토리 필터링 | C2\~C3 |
| B-C02 | 아이템 필터링 및 정렬 | C1\~C3 |
| B-C03 | 아이템 획득 | C2\~C3 |
| B-C04 | 아이템 소비 | C2\~C3 |
| B-C05 | 장비 교체 | C2\~C3 |
| B-C06 | 상태이상 추가 및 제거 | C2\~C3 |
| B-C07 | 파티 스탯 집계 | C3 |
| B-C08 | 퀘스트 완료 및 보상 지급 | C3 |
| B-C09 | 엔티티 생성 및 삭제 | C1\~C3 |
| B-C10 | 월드 상태 집계 | C1\~C3 |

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
    public int CheckpointId;
    public int Turn;
    public long Tick;

    public int CommandCount;
    public ulong StateChecksum;
}
```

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

- 가변 속성

- 생성 및 삭제된 엔티티

- 현재 턴 및 틱

- 난수 생성기 상태

- ID 생성기 상태

읽기 전용 Master Data는 복구 대상에서 제외한다.

## 13.6 롤백 테스트

| ID | 테스트 |
| - | - |
| C-R01 | HP 변경 복구 |
| C-R02 | 좌표 변경 복구 |
| C-R03 | 아이템 소비 복구 |
| C-R04 | 상태이상 복구 |
| C-R05 | 엔티티 사망 복구 |
| C-R06 | 광역 전투 복구 |
| C-R07 | 퀘스트 보상 복구 |
| C-R08 | N턴 이전 복구 |
| C-R09 | Undo/Redo 반복 |
| C-R10 | 복구 후 새로운 분기 |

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
| RocksDB Snapshot/Checkpoint | 지원 범위에 따른 별도 비교 |

SQLite Savepoint는 커밋된 과거 상태의 자동 복구 또는 Redo 기능을 제공하는 것으로 간주하지 않는다.

RocksDB Snapshot 역시 독립적인 Undo/Redo 구현과 동일하게 취급하지 않는다.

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

## 14.3 테스트 목록

| ID | 테스트 |
| - | - |
| A-01 | 전체 Bulk Load |
| A-02 | PK 단건 조회 |
| A-03 | 범위 조건 조회 |
| A-04 | 복합 조건 조회 |
| A-05 | 조건 검색 및 정렬 |
| A-06 | 아이템 효과 관계 조회 |
| A-07 | 다중 관계 조회 |
| A-08 | 부분 필드 Projection |
| A-09 | 데이터 집계 |
| A-10 | 가변 속성 조회 |

## 14.4 비교 엔진

- SQLite Native

- SQLite ORM

- LiteDB

- RocksDB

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

엔진별 물리적 저장 데이터를 공통 논리 모델로 변환한다.

다음 규칙을 적용한다.

1. 데이터 종류별로 분리한다.

2. 고유 식별자를 기준으로 정렬한다.

3. 가변 속성의 키 순서를 정규화한다.

4. 숫자 및 Boolean 표현을 통일한다.

5. 부동소수점 비교 정책을 명시한다.

6. 동일한 직렬화 규칙을 적용한다.

7. 전체 논리 상태 해시를 생성한다.

검증 결과가 일치하지 않는 경우 해당 벤치마크 결과를 유효한 성능 결과로 처리하지 않는다.

## 16.4 실패 검증

복합 트랜잭션의 중간 단계에서 의도적으로 실패를 발생시켜 부분 상태 변경이 남아 있는지 확인한다.

성공 경로뿐만 아니라 실패 및 취소 경로도 검증한다.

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

GameData_V2_S10K_C2_Mid_Sparse.db
```

## 17.3 저장 경로

```text
StreamingAssets/
└── V2/
    ├── SQLite/
    │   ├── Relational/
    │   ├── Document/
    │   └── Sparse/
    ├── LiteDB/
    ├── RocksDB/
    └── Manifest/
```

## 17.4 Dataset Manifest

각 데이터셋에는 다음 메타데이터를 기록한다.

- DatasetId

- SchemaVersion

- DataSeed

- RuntimeScale

- MasterScale

- Complexity

- Shape

- Format

- DistributionProfile

- LogicalRecordCounts

- PhysicalRecordCounts

- CanonicalStateHash

- DataSourceSize

- GeneratorVersion

동일한 파일명에 서로 다른 Seed 또는 생성 프로파일이 충돌하지 않도록 DatasetId 또는 별도 경로를 사용한다.

# 18. 프로젝트 구조

다음 구조를 목표 아키텍처로 사용한다.

```text
Assets/01.Scripts/
│
├── Data/
│   ├── Canonical/
│   │   ├── MasterDataModels.cs
│   │   ├── RuntimeDataModels.cs
│   │   └── CanonicalDataSet.cs
│   │
│   ├── Shapes/
│   │   ├── RelDataModels.cs
│   │   ├── DocDataModels.cs
│   │   └── SparseDataModels.cs
│   │
│   └── Mapping/
│       ├── RelationalMapper.cs
│       ├── DocumentMapper.cs
│       └── SparseMapper.cs
│
├── Builder/
│   ├── BenchmarkDataSpec.cs
│   ├── CanonicalDataGenerator.cs
│   ├── DataDistributionGenerator.cs
│   └── FormatBuilder/
│
├── Workload/
│   ├── GameCommand.cs
│   ├── WorkloadSpec.cs
│   ├── WorkloadGenerator.cs
│   └── WorkloadProfile.cs
│
├── Benchmark/
│   ├── Common/
│   ├── ResearchA/
│   ├── ResearchB/
│   └── ResearchC/
│
├── Engines/
│   ├── SQLiteNative/
│   ├── SQLiteORM/
│   ├── LiteDB/
│   ├── RocksDB/
│   └── Collection/
│
└── Util/
```

위 구조는 목표 구조이며 즉시 전체 프로젝트를 이동하거나 재작성해야 한다는 의미는 아니다.

기존 구조를 분석하고 필요한 부분부터 점진적으로 적용한다.

Unity의 .meta 파일 및 GUID 참조를 보존한다.

# 19. 단계별 구현 계획

## Phase 0 — 기존 프로젝트 분석

우선순위: P0

- AGENTS.md 및 프로젝트 지침 확인

- README 및 기존 연구 명세 확인

- 기존 데이터 모델 분석

- 데이터 생성기 분석

- Format Builder 분석

- Query Engine 분석

- 기존 테스트 및 로깅 구조 분석

- 변경 영향 범위 정리

- Graphify 자료 최신 여부 확인

산출물:

- 기존 구조 분석 결과

- 변경 대상 파일 목록

- 재사용 대상 목록

- 구현 계획

## Phase 1 — Canonical Data Model

우선순위: P0

- Master Data 모델 정의

- Runtime Data 모델 정의

- CanonicalDataSet 정의

- C1\~C3 누적 복잡도 적용

- 데이터 불변 조건 정의

- 기존 모델과 신규 모델의 호환성 검토

완료 조건:

- 공통 논리 모델 컴파일 성공

- 모든 복잡도 모델 생성 가능

- 필드 타입 일관성 확보

## Phase 2 — 공통 데이터 생성기

우선순위: P0

- CanonicalDataGenerator 구현

- Seed 기반 결정론적 생성

- Scale 적용

- Complexity 적용

- 데이터 분포 적용

- 참조 무결성 검증

- Dataset Manifest 생성

완료 조건:

- 동일 Seed에서 동일 논리 상태 생성

- 모든 참조 유효

- 데이터 불변 조건 충족

## Phase 3 — Shape Mapper 및 Format Builder

우선순위: P0

- Relational Mapper 구현

- Document Mapper 구현

- 기존 Format Builder 연동

- Canonical Model 역변환 검증

- SQLite 및 LiteDB 데이터 생성

Sparse Mapper는 기본 구현 이후 확장할 수 있다.

완료 조건:

- 동일 Canonical Dataset의 물리적 변환 성공

- 역변환 상태 해시 일치

## Phase 4 — 연구 B안 Hot-Path

우선순위: P0

- Collection 기준군 구현

- Optimized Collection 기준군 구현

- SQLite Native In-Memory 연동

- SQLite ORM In-Memory 연동

- LiteDB In-Memory 연동

- Hot-Path 테스트 구현

- 공통 측정 지표 적용

## Phase 5 — 연구 B안 Cold-Path 및 Mixed-Path

우선순위: P0

- Cold-Path 테스트 구현

- 복합 트랜잭션 구현

- 공통 Workload Trace 생성

- Mixed-Path 틱 시뮬레이션 구현

- 프레임 예산 측정

- 최종 상태 검증

## Phase 6 — 연구 C안

우선순위: P1

- Checkpoint 모델 구현

- Transaction Rollback 구현

- Snapshot 기반 복구 구현

- 변경 이력 기반 복구 구현

- Undo/Redo 구현

- 분기 실행 검증

- 저장 및 재로드 검증

## Phase 7 — Sparse 확장

우선순위: P1

- Sparse Mapper 구현

- Typed EAV 구현

- 동적 속성 저장 및 검색

- 가변 속성 추가 및 제거

- Sparse 기반 B/C안 검증

## Phase 8 — 연구 A안 연동

우선순위: P2

- 기존 QuerySpec 확장

- 신규 Master Data 모델 연동

- Bulk Load 수정

- QueryResult 정합성 검증

- 기존 연구 결과와 V2 결과 분리

## Phase 9 — 최종 연구 검증

- 전체 테스트 실행

- 오류 및 실패 결과 검토

- 벤치마크 결과 정리

- 메모리 및 시간 측정 분석

- 연구 결론 작성

- README 및 개발 문서 갱신

# 20. 구현 완료 조건

## 20.1 데이터 모델

- [ ] Master Data와 Runtime Data가 분리되어 있다.

- [ ] Canonical Model이 존재한다.

- [ ] C1\~C3가 누적 확장 구조이다.

- [ ] 모든 Shape에서 공통 논리 데이터를 보존한다.

- [ ] 참조 무결성을 검증한다.

- [ ] 동일 Seed에서 동일 데이터가 생성된다.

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

## 21.6 최초 작업 지시

최초 작업에서는 Phase 0만 수행한다.

기존 프로젝트의 구조 및 실제 소스코드를 분석하고 본 명세서의 적용 가능성을 검토한다.

즉시 전체 데이터 모델을 수정하지 않는다.

기존 연구 A안의 구현을 최대한 재사용하면서 B안과 C안을 지원할 수 있는 구체적인 변경 계획을 작성한다.

분석 및 구현 계획이 확정된 이후 Phase 1을 진행한다.

---

# 최종 연구 방향

본 프로젝트의 최종 연구 주제는 다음과 같다.

**인메모리 데이터베이스 기반 게임 런타임 상태 관리 아키텍처의 실용성 및 성능 검증 연구**

연구 B안을 핵심으로 진행하고, 연구 C안을 통해 상태 저장 및 복구 측면의 활용 가능성을 검증한다.

연구 A안은 공통 데이터 아키텍처의 Master Data 관리 성능을 검증하는 보조 연구로 활용한다.

최종적으로 DB 단독 관리, 기존 컬렉션 관리 및 하이브리드 관리 방식의 적용 가능성을 비교한다.

---

# 설계 검증 상태

본 문서는 구현 전 설계 명세서이다.

데이터 생성 비율, 워크로드 비율, 기본 측정 횟수 및 프레임 예산은 초기 연구 설정값이며 실측 결과가 아니다.

기존 프로젝트 전체 소스코드에 대한 컴파일 및 실행 검증은 수행하지 않았다.

실제 구현 과정에서 발견되는 엔진 제약 및 기존 코드와의 충돌은 별도로 기록하고 검토한다.
