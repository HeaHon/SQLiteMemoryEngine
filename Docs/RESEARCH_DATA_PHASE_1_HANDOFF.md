# Claude Code 구현 지시서 — Phase 1 Canonical Data Model

**Phase 1에서 끝낸다.** B안과 C안이 공유할 저장소 독립적인 Canonical 모델과 상태 검증기를 추가한다. C1/C2/C3를 직접 만든 소형 fixture로 검증하고 Unity에서 컴파일한다. 기존 A안과 V1의 동작 및 데이터를 보존한다. [Phase 0 보고서](RESEARCH_DATA_PHASE_0.md) · [V2 재설계 명세 §6~§8 및 §19](RESEARCH_DATA_DESIGN.md) · [저장소 지침](../AGENTS.md)

## 1. 작업 범위와 보호 경계

| 추가 경로 | 역할 |
| --- | --- |
| `Assets/01.Scripts/Data/Canonical/MasterDataModels.cs` | Master 정의, 분류 enum, 읽기 전용 Master 컨테이너 |
| `Assets/01.Scripts/Data/Canonical/RuntimeDataModels.cs` | Runtime 상태, Typed Attribute, `WorldState`와 Runtime 컨테이너 |
| `Assets/01.Scripts/Data/Canonical/CanonicalDataSet.cs` | 스키마 버전 2, 기존 `DataComplexity`, Master/Runtime 묶음 |
| `Assets/01.Scripts/Data/Canonical/CanonicalStateValidator.cs` | 현재 상태의 키·참조·타입·단계별 불변 조건 검사 |
| `Assets/01.Scripts/Editor/ResearchDataValidation.cs` | 하드코딩한 fixture, 양성·음성 검증, 전역 `ResearchDataValidation` 클래스의 Unity 배치 진입점 |

새 폴더·스크립트에서 Unity가 생성하는 `.meta`도 변경 목록에 포함한다. Canonical 타입은 `SQLiteMemoryEngine.ResearchData.Canonical` 네임스페이스를 사용한다. `Builder/BenchmarkDataEnems.cs`의 전역 `DataComplexity`를 현재 값 그대로 참조한다. 새 asmdef 없이 기존 런타임 및 Editor 어셈블리 경계를 사용한다.

**쓰기 금지 범위**는 기존 V1 모델·생성기·Builder·패키지·어셈블리, A안의 Query/Load/UI·벤치마크·로그, 기존 씬·프리팹·`.meta`, `Assets/StreamingAssets` 전체와 기존 설계 문서다. V1 생성 메뉴나 A안 측정은 실행하지 않는다. 프로젝트 전체 컴파일로 기존 호출부가 함께 컴파일되는지 확인한다. 변경 범위는 새 파일과 해당 `.meta`로 제한하며, 시작할 때의 작업 트리와 끝의 diff를 비교한다.

Phase 2 이후의 Generator, Seed/분포, Manifest, Canonical State Hash, Shape Mapper, DB 쓰기·로더, Workload, Rollback, V2 A안 연동은 후속 작업에 둔다. 여기서는 유효한 상태를 정의하고, 삭제 뒤 고아 참조가 남은 상태를 검출한다.

## 2. 공통 타입과 복잡도

- `CanonicalDataSet`은 `SchemaVersion = 2`, `Complexity`, `Master`, `Runtime`을 가진다. Shape·포맷·저장 경로·Scale·Seed는 데이터셋 내용의 일부로 넣지 않는다. Master와 Runtime 양쪽을 생성 시 전달하고, 컬렉션은 빈 목록으로 표현한다. 컨테이너는 항상 하나의 `WorldState`를 가진다.
- Master 레코드는 생성 후 값을 바꿀 수 없게 하고, 컨테이너도 입력 목록과 분리된 읽기 전용 컬렉션으로 노출한다. Runtime은 세션이 상태를 갱신할 수 있는 표현을 허용하되 레코드의 키는 생성 후 유지한다. Master와 Runtime은 Unity·SQLite·BSON·직렬화 속성 및 V1 DTO에 의존하지 않는다.
- 기본 ID, 수량, 레벨, 스탯, 내구도, 남은 기간은 표의 예외를 제외하고 `int`다. 모든 ID와 FK는 양수다. 별도 키 공간인 Entity·Inventory·Status 사이의 같은 값은 허용한다. 이름은 `string`이며 공백만으로 구성된 이름을 거부한다. 실수 필드의 허용 범위는 표를 따른다.
- 표의 분류와 상태는 명시적 값의 `enum : int`로 정의한다. `EntityType`의 유일한 선언을 Master와 Runtime에서 공유한다. 값 0은 아래에 명시된 enum에서만 유효하다. 임의 정수 캐스트가 들어오면 검증에서 거부한다. 열거값은 Phase 1에 필요한 최소 분류로 시작한다.
- C1에는 C2/C3 전용 목록이 비어 있어야 하고 C2에는 C3 전용 목록이 비어 있어야 한다. 혼합 단계 모델은 한 번만 정의한다. 상위 단계는 하위 단계의 레코드를 같은 필드와 타입으로 보존한다. 모듈이 활성화돼 있어도 해당 목록은 비어 있을 수 있다. 예를 들어 인벤토리가 없는 엔티티도 유효하다.

### 분류 값

| enum | 값 |
| --- | --- |
| `EntityType` | `Hero=1, Monster=2, Npc=3, Boss=4, Summon=5` |
| `ItemType` | `Weapon=1, Armor=2, Consumable=3, Material=4` |
| `ItemRarity` | `Common=1, Uncommon=2, Rare=3, Epic=4, Legendary=5` |
| `ZoneType` | `Town=1, Field=2` |
| `ItemTagId` | `Offensive=1, Defensive=2, Recovery=3`. Phase 1의 닫힌 태그 목록으로 사용한다. |
| `StatusType` | `Poison=1, Buff=2` |
| `EffectType` | `AttackModifier=1, DefenseModifier=2, RestoreHp=3` |
| `TargetType` | `Self=1, SingleEntity=2, Area=3` |
| `QuestType` | `Hunt=1, Collect=2` |
| `SlotType` | `MainHand=1, Body=2` |
| `QuestProgressState` | `InProgress=1, Completed=2, Rewarded=3` |
| `RelationType` | `Ally=1, Enemy=2` |
| `PartyRole` | `Leader=1, Member=2` |
| `AttributeValueType` | `Integer=0, Real=1, Text=2, Boolean=3` |

## 3. Master 모델의 키·타입·조건

키 열에는 레코드의 유일성 단위를 적었다. FK 대상은 같은 데이터셋 안에 있어야 한다.

| 도입 | 모델 | 키 | 나머지 필드와 조건 |
| --- | --- | --- | --- |
| C1 | `CharacterDefinition` | `DefinitionId` | `Name: string`, `EntityType: EntityType`, `BaseHp > 0`, `BaseMp ≥ 0`, `BaseAttack ≥ 0`, `BaseDefense ≥ 0` |
| C1 | `ItemDefinition` | `ItemId` | `Name: string`, `ItemType: ItemType`, `Rarity: ItemRarity`, `Price ≥ 0`, `RequiredLevel ≥ 1`, `BaseAttack ≥ 0`, `BaseDefense ≥ 0` |
| C1 | `ZoneDefinition` | `ZoneId` | `Name: string`, `ZoneType: ZoneType`, `RecommendedLevel ≥ 1` |
| C2 | `ItemTag` | `(ItemId, TagId)` | `ItemId → ItemDefinition`, `TagId: ItemTagId` |
| C2 | `StatusDefinition` | `StatusId` | `StatusType: StatusType`, `MaxStacks > 0`, `DefaultDuration > 0`(틱) |
| C2 | `EffectDefinition` | `EffectId` | `EffectType: EffectType`, `Value: int`(부호 있는 효과 값) |
| C2 | `ItemEffectLink` | `(ItemId, EffectId)` | 각각 `ItemDefinition`, `EffectDefinition` 참조 |
| C3 | `SkillDefinition` | `SkillId` | `Name: string`, `MpCost ≥ 0`, `Cooldown ≥ 0`(틱), `TargetType: TargetType` |
| C3 | `SkillEffectLink` | `(SkillId, EffectId)` | 각각 `SkillDefinition`, `EffectDefinition` 참조 |
| C3 | `QuestDefinition` | `QuestId` | `Name: string`, `QuestType: QuestType`, `RequiredProgress > 0` |
| C3 | `QuestReward` | `(QuestId, ItemId)` | 각각 `QuestDefinition`, `ItemDefinition` 참조. `Quantity > 0`. |
| C3 | `LootTableEntry` | `(LootTableId, ItemId)` | `LootTableId`는 하나 이상의 행이 있는 그룹의 ID이며 별도 헤더는 두지 않는다. `ItemId → ItemDefinition`, `Weight > 0`. |

## 4. Runtime 모델의 키·타입·조건

| 도입 | 모델 | 키 | 나머지 필드와 조건 |
| --- | --- | --- | --- |
| C1 | `EntityState` | `EntityId` | `DefinitionId → CharacterDefinition`, `EntityType: EntityType`은 정의와 일치. `Level ≥ 1`, `MaxHp > 0`, `MaxMp ≥ 0`, `0 ≤ CurrentHp ≤ MaxHp`, `0 ≤ CurrentMp ≤ MaxMp`, `Attack/Defense ≥ 0`, `IsAlive: bool`은 `CurrentHp > 0`과 일치. |
| C1 | `TransformState` | `EntityId` | `EntityId → EntityState`, `ZoneId → ZoneDefinition`, `PosX/PosY/PosZ: float`는 유한값. 생존 여부와 무관하게 엔티티마다 정확히 한 건. |
| C1 | `WorldState` | 데이터셋당 한 건 | `CurrentTick: long ≥ 0`, `CurrentTurn: int ≥ 0`, `RandomState: ulong`. `NextEntityId`, `NextInventoryInstanceId`, `NextStatusInstanceId`는 각각 같은 키 공간의 현존 최댓값보다 커야 한다. 빈 공간에서는 양수면 유효하다. |
| C2 | `InventoryEntry` | `InstanceId` | `OwnerId → EntityState`, `ItemId → ItemDefinition`, `Quantity > 0`, `0 ≤ Durability ≤ 100`. `Quantity = 0`인 행은 유효한 상태에서 제거된 상태여야 한다. |
| C2 | `EquipmentState` | `(EntityId, SlotType)` | `EntityId → EntityState`, `SlotType: SlotType`, `InstanceId → InventoryEntry`. 소유자는 같은 Entity여야 하고 한 `InstanceId`는 최대 한 슬롯에 장착된다. `MainHand`는 Weapon, `Body`는 Armor를 허용한다. |
| C2 | `StatusInstance` | `InstanceId` | `EntityId → EntityState`, `StatusId → StatusDefinition`, `Stacks > 0`, `RemainingTicks > 0`. 같은 `(EntityId, StatusId)`의 모든 인스턴스 `Stacks` 합이 `MaxStacks` 이하여야 한다. 합은 `long`으로 계산한다. `RemainingTicks = 0`이면 만료돼 제거된 상태를 기대한다. |
| C3 | `SkillState` | `(EntityId, SkillId)` | 각각 `EntityState`, `SkillDefinition` 참조. `RemainingCooldown ≥ 0`(틱). |
| C3 | `QuestState` | `(EntityId, QuestId)` | 각각 `EntityState`, `QuestDefinition` 참조. `State: QuestProgressState`, `0 ≤ Progress ≤ RequiredProgress`. `InProgress`는 목표 미만, `Completed/Rewarded`는 목표와 같다. 미수락 상태는 행의 부재로 표현한다. |
| C3 | `EntityRelation` | `(SourceId, TargetId, RelationType)` | 두 ID 모두 `EntityState` 참조. 방향이 있는 관계이며 이 단계의 Ally/Enemy는 자기 자신을 가리킬 수 없다. 역방향 관계가 필요하면 명시적으로 한 행을 추가한다. |
| C3 | `PartyMember` | `(PartyId, EntityId)` | `PartyId`는 멤버십의 양수 그룹 ID. `EntityId → EntityState`, `Role: PartyRole`. 별도 Party 헤더나 파티 간 가입 제한은 모델에 추가하지 않는다. |
| C3 | `EntityAttribute` | `(EntityId, AttributeId)` | `EntityId → EntityState`, `AttributeId: int`, `ValueType: AttributeValueType`, `IntValue: long`, `RealValue: double`, `TextValue: string`(비활성일 때 null). 아래 표현 규칙을 적용한다. |

**Typed Attribute.** Integer는 `IntValue`, Boolean은 `IntValue` 0/1, Real은 유한한 `RealValue`, Text는 null이 아닌 `TextValue`를 사용한다. 빈 문자열은 유효하다. 비활성 숫자 슬롯은 0, 비활성 텍스트 슬롯은 null이다. Phase 1에 예약한 `AttributeId = 5`는 `LootTableId`를 뜻하며 Integer로만 저장한다. 값은 양수 `int` 범위이며 하나 이상의 `LootTableEntry`가 있는 그룹을 가리킨다. 일반 속성은 양수 ID를 쓴다. 키의 부재로 속성 없음, 명시적으로 저장한 0·false·빈 문자열로 값 있음을 표현한다.

**사망과 삭제.** 사망한 Entity는 `CurrentHp = 0`, `IsAlive = false`로 남으며 참조 대상이 될 수 있다. Entity가 삭제된 후의 유효 상태에는 그 ID를 가리키는 Transform, 인벤토리, 장비, Status, Skill/Quest, 관계의 양쪽 끝, 파티 멤버십, Attribute가 없어야 한다. 인벤토리 삭제 후에도 해당 장비 참조를 남길 수 없다. Phase 1 검증기는 고아 참조를 보고한다. 상태를 변경하는 삭제·해제 동작은 후속 엔진 세션에서 구현한다.

**WorldState.** `RandomState`는 64비트 원본 값을 보관한다. fixture에서 부호 비트가 켜진 값을 그대로 읽어 검증한다. 이 단계에서 PRNG 알고리즘, 상태 직렬화 또는 ID 할당 메서드를 정하지 않는다. 이후 할당기가 생기면 삭제·복구 과정에서도 카운터 상태 보존을 함께 검증한다.

## 5. 검증기 계약

- `CanonicalStateValidator.Validate(CanonicalDataSet)`는 검증 이슈를 반환하고 유효한 데이터에 빈 결과를 반환한다. 각 이슈에서 위반 규칙, 레코드 종류, 해당 키를 식별할 수 있게 한다. 음성 fixture는 동작과 직접 관련된 이슈를 확인하며 진단 문구 전체나 출력 순서에 의존하지 않는다.
- 먼저 검증 가능한 컬렉션의 키를 확인하고, FK·범위·복잡도·교차 레코드 조건을 검사한다. 중복 키와 고아 참조는 진단으로 기록한다. 잘못된 값 때문에 키 인덱스 작성 중 예외가 터지거나 검사를 통과하는 경우를 막는다. null 항목처럼 표현이 허용하는 잘못된 입력도 명시적으로 처리한다.
- 검증 중 데이터를 고치거나 행을 삭제하지 않는다. 검증 결과에 의존하는 향후 실행 경로가 같은 상태를 비교할 수 있도록 입력을 그대로 유지한다. 성능 측정 경로와 캐시 최적화는 이 단계의 작업 범위 밖이다.

## 6. 수동 작성 fixture

아래 행을 코드에 고정값으로 작성한다. C2는 C1을 만들고 추가 행을 채우며 C3은 C2에서 이어서 만든다. 호출마다 독립적인 Runtime을 만들고 음성 케이스마다 새 fixture를 사용한다. `CurrentTick`, 턴, 다음 ID 등 하위 단계 값도 그대로 보존한다.

### C1 기본 행

| 모델 | 필드 순서 | 행 |
| --- | --- | --- |
| CharacterDefinition | DefinitionId, Name, EntityType, BaseHp, BaseMp, BaseAttack, BaseDefense | `(11, "Hero", Hero, 100, 40, 12, 8)` · `(12, "Wolf", Monster, 80, 0, 9, 3)` |
| ItemDefinition | ItemId, Name, ItemType, Rarity, Price, RequiredLevel, BaseAttack, BaseDefense | `(501, "Sword", Weapon, Rare, 100, 1, 5, 0)` · `(502, "Armor", Armor, Common, 80, 1, 0, 4)` · `(503, "Potion", Consumable, Common, 10, 1, 0, 0)` |
| ZoneDefinition | ZoneId, Name, ZoneType, RecommendedLevel | `(1, "Camp", Town, 1)` · `(2, "Field", Field, 1)` |
| EntityState | EntityId, DefinitionId, EntityType, Level, CurrentHp, MaxHp, CurrentMp, MaxMp, Attack, Defense, IsAlive | `(1, 11, Hero, 3, 75, 100, 20, 40, 12, 8, true)` · `(2, 12, Monster, 2, 0, 80, 0, 0, 9, 3, false)` |
| TransformState | EntityId, ZoneId, PosX, PosY, PosZ | `(1, 1, 1.5f, -2f, 0f)` · `(2, 2, -4f, 0f, 3f)` |
| WorldState | CurrentTick, CurrentTurn, RandomState, NextEntityId, NextInventoryInstanceId, NextStatusInstanceId | `(10L, 2, 0x8000_0000_0000_0001UL, 3, 104, 203)` |

### C2 추가 행

| 모델 | 필드 순서 | 행 |
| --- | --- | --- |
| ItemTag | ItemId, TagId | `(501, Offensive)` · `(502, Defensive)` · `(503, Recovery)` |
| StatusDefinition | StatusId, StatusType, MaxStacks, DefaultDuration | `(21, Poison, 3, 6)` |
| EffectDefinition | EffectId, EffectType, Value | `(31, AttackModifier, 5)` · `(32, RestoreHp, 20)` |
| ItemEffectLink | ItemId, EffectId | `(501, 31)` · `(503, 32)` |
| InventoryEntry | InstanceId, OwnerId, ItemId, Quantity, Durability | `(101, 1, 501, 1, 90)` · `(102, 1, 502, 1, 100)` · `(103, 1, 503, 2, 0)` |
| EquipmentState | EntityId, SlotType, InstanceId | `(1, MainHand, 101)` · `(1, Body, 102)` |
| StatusInstance | InstanceId, EntityId, StatusId, Stacks, RemainingTicks | `(201, 1, 21, 1, 4)` · `(202, 1, 21, 2, 2)` |

### C3 추가 행

| 모델 | 필드 순서 | 행 |
| --- | --- | --- |
| SkillDefinition | SkillId, Name, MpCost, Cooldown, TargetType | `(41, "Strike", 5, 8, SingleEntity)` |
| SkillEffectLink | SkillId, EffectId | `(41, 31)` |
| QuestDefinition | QuestId, Name, QuestType, RequiredProgress | `(61, "Hunt", Hunt, 3)` |
| QuestReward | QuestId, ItemId, Quantity | `(61, 503, 2)` |
| LootTableEntry | LootTableId, ItemId, Weight | `(71, 501, 1)` · `(71, 503, 4)` |
| SkillState | EntityId, SkillId, RemainingCooldown | `(1, 41, 0)` |
| QuestState | EntityId, QuestId, Progress, State | `(1, 61, 2, InProgress)` |
| EntityRelation | SourceId, TargetId, RelationType | `(1, 2, Enemy)` · `(2, 1, Enemy)` |
| PartyMember | PartyId, EntityId, Role | `(81, 1, Leader)` · `(81, 2, Member)` |
| EntityAttribute | EntityId, AttributeId, ValueType, IntValue, RealValue, TextValue | `(1, 1, Integer, 3_000_000_000L, 0d, null)` · `(1, 2, Real, 0L, 0.125d, null)` · `(1, 3, Text, 0L, 0d, "")` · `(1, 4, Boolean, 0L, 0d, null)` · `(2, 5, Integer, 71L, 0d, null)` |

**양성 검증.** Master/Runtime 건수는 C1 **7/5**, C2 **15/12**, C3 **21/23**이다. Runtime 건수에 WorldState 한 건이 포함된다. 세 fixture에서 모든 모델 목록과 키가 표와 맞고 검증 결과가 비어 있어야 한다. 중첩 비교는 C2의 C1 부분과 C3의 C2 부분에서 키뿐 아니라 모든 하위 단계 값을 대조한다. 높은 비트의 `RandomState`, signed 64비트 정수 속성, 빈 문자열, false, HP 0의 사망 Entity, 합이 정확히 3인 Poison 두 행도 확인한다.

### 음성 검증과 삭제 사례

각 입력은 유효한 fixture에서 독립적으로 바꾼다.

| 검증 항목 | 변경과 기대 결과 |
| --- | --- |
| 복잡도·키 | C1에 인벤토리 한 건을 넣으면 복잡도 위반. C2에 SkillDefinition을 넣으면 복잡도 위반. 중복 Entity 1, 중복 `(501, Offensive)`, 중복 슬롯 `(1, MainHand)`는 각각 해당 키 위반. 같은 사람의 같은 아이템 ID를 서로 다른 인스턴스 ID로 보유하는 것은 허용. |
| FK 및 카디널리티 | Entity 1의 DefinitionId를 999로 변경, Transform 1 제거, Transform 2의 ZoneId를 999로 변경, ItemEffectLink의 EffectId를 999로 변경한다. 각각 정의·1:1 Transform·지역·효과 참조 조건을 검출한다. |
| 타입·스탯 | Entity 1의 EntityType을 Monster로 바꾸거나 분류에 99를 넣는다. HP -1, MaxHp 초과, MP 초과, 사망 플래그 불일치, 좌표 NaN 또는 무한대를 각각 검출한다. |
| 인벤토리·장비 | Inventory 103의 수량을 0 또는 -1로 변경, 내구도를 101로 변경, Inventory 101의 Owner를 Entity 2로 변경, Inventory 101을 삭제하고 장비를 남긴다. 각각 수량·내구도·소유권·고아 장비 조건을 검출한다. Body 장착 행을 제거하고 MainHand에 102를 지정하면 슬롯 위반이다. Body 장착 행을 그대로 두고 MainHand를 102로 바꾸면 중복 장착도 보고한다. |
| 상태이상·퀘스트 | Status 202의 Stacks를 3으로 바꿔 총합 4, 또는 RemainingTicks를 0으로 변경한다. Quest 61을 Progress 2인 채 Completed로 바꾸고, 별도로 Progress 4를 시험한다. 각 범위·상태 결합 오류를 식별한다. |
| 가변 속성 | Boolean의 IntValue 2, Real의 NaN, Text의 null, Integer의 비활성 TextValue, Attribute 5의 존재하지 않는 LootTableId를 각각 검사한다. |
| WorldState | `CurrentTick = -1`, `NextEntityId = 2`, `NextInventoryInstanceId = 103`, `NextStatusInstanceId = 202`를 각각 거부한다. C1의 빈 Inventory/Status에 대해 다음 ID 1은 허용한다. |
| 실제 삭제 이후 상태 | C3에서 Entity 1만 제거하면 소유 하위 상태, 양방향 관계, PartyMember, Attribute의 고아 참조를 검출한다. 새 fixture에서 Entity 1과 그 참조 행을 수동으로 함께 제거하면 유효하다. Entity 2와 Master는 유지하고 키 카운터는 원래 값을 유지한다. |
| Master 변경 격리 | 생성자에 전달한 Master 입력 목록에 행을 추가해도 이미 생성된 Master 목록과 건수가 유지된다. 서로 독립적으로 작성한 두 fixture에서 하나의 Runtime 수정이 다른 Runtime을 바꾸지 않는지 확인한다. |

## 7. 실행과 완료 보고

1. 현재 브랜치에서 작업 시작 전 `git status --short --untracked-files=all`을 기록한다. Unity 버전은 `ProjectSettings/ProjectVersion.txt`를 따른다. 수동 fixture는 Editor에서만 실행되며 Unity의 기존 씬이나 StreamingAssets를 읽고 쓰지 않는다.
2. `ResearchDataValidation.RunPhase1`을 public static Editor 배치 진입점으로 제공한다. Unity가 컴파일한 뒤 위 양성·음성 fixture를 모두 실행하고 케이스별 통과·실패와 최종 건수를 기록한다. 배치는 전체 성공 시 0, 검증 실패나 예상 밖 예외 시 0이 아닌 종료 코드를 반환하도록 연결한다. 실행 시 `-batchmode -nographics -projectPath <저장소>`, `-executeMethod ResearchDataValidation.RunPhase1`, `-logFile <임시 로그 경로>`를 사용한다. 구현이 Editor 종료를 명시적으로 처리하도록 하고 결과는 프로세스 종료 코드와 로그 양쪽에서 확인한다.
3. 모든 Phase 1 신규 코드의 Unity 컴파일, C1~C3 양성 fixture와 표의 음성 검증, V1·A안 경로 변경 없음이 완료 기준이다. 끝에 최초 작업 트리와 상태를 비교해 추가 파일 및 `.meta`만 이 작업의 변경인지 확인한다. Unity 실행 환경이 없거나 실행이 차단되면 실제로 확인한 범위와 미검증 항목을 구분한다.
4. 인계 보고에 추가 파일, 확정한 키·타입·불변 조건, 실제 Unity 실행 명령·종료 코드·fixture 결과, V1/A안 보호 확인, 명세와 달라진 점을 적는다. Phase 2 작업은 시작하지 않는다.
