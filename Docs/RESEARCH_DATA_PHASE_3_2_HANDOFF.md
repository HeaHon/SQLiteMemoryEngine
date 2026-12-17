# Phase 3.2 구현 지시서 — LiteDB Relational

기준은 [RESEARCH_DATA_DESIGN.md](RESEARCH_DATA_DESIGN.md)의 §7.13, §9.1·§9.4, §16, §17.3·§17.4 및 §19다. 작업 전 Git 상태와 프로젝트 지침을 확인한다. Phase 3.1 검증 기준은 Unity 6000.3.14f1에서 Phase 3.1 158개, Phase 3 259개, Phase 2 177개, Phase 1 133개 통과였다. Phase 3.2의 결과는 구현 후 별도로 기록한다. [AGENTS.md](../AGENTS.md) · [README.md](../README.md) · [CLAUDE.md](../CLAUDE.md)

## 1. 범위와 발행 계약

- `V2StorageFormat.LiteDB` × `DataShape.Relational`만 추가한다. `V2DatasetBuilder.CreateBuilder` 및 기존 V2 Editor 도구의 선택 목록·안내에 등록한다. 전체 지원 조합은 네 개가 된다. Sparse 두 조합은 계속 `Unsupported`로 처리한다.
- 같은 `CanonicalDataGenerator.Generate(spec)` 결과를 `IV2FormatBuilder`와 공통 `V2DatasetBuilder.Build`·`VerifyPublished` 경로에 전달한다. 새 조합 최초 `StorageSchemaVersion`은 `1`이다. 논리 SchemaVersion, GeneratorVersion, CanonicalHashFormatVersion, DatasetId와 Canonical State Hash는 기존 논리 계약을 따른다.
- 발행 경로는 `V2/LiteDB/Relational/<RuntimeScale>/<DatasetId>/GameData_V2_<RuntimeScale>_<Complexity>_Relational.{db,manifest.json}`이다. 이 단계의 직접 생성·변조·재개방 검증은 격리 Unity 프로젝트와 별도 임시 출력 루트에서만 실행한다.
- 기존 A안, V1 메뉴·생성기·데이터, `Assets/StreamingAssets/V2` 발행 파일, 기존 세 조합의 저장 스키마·버전, Phase 3.1 JSON 언더플로 검증을 보존한다. Phase 3.3 이후 기능, 144개 전수 생성, 연구 벤치마크와 브랜치 병합은 이번 범위 밖이다.

## 2. 모델별 컬렉션과 키

Master 12종과 Runtime 11종을 [RelationalMapper](../Assets/01.Scripts/Data/Mapping/RelationalMapper.cs)의 테이블 이름과 컬럼 순서에 대응시킨다. 모델 행 하나를 최상위 필드로 된 BSON 문서 한 건으로 저장한다. 참조 키와 PK 구성 요소는 그 이름의 별도 BSON 필드에 둔다. `v2_artifact_meta`는 기존 LiteDB 헤더 형식으로 추가한다. Entity 문서와는 독립된 Transform, Inventory, Equipment 등 각 컬렉션을 사용한다.

| 구분 | 컬렉션 | 키 구성 필드 순서 |
| --- | --- | --- |
| Master | `v2_character_definition` | `definition_id` |
| Master | `v2_item_definition` | `item_id` |
| Master | `v2_zone_definition` | `zone_id` |
| Master | `v2_item_tag` | `item_id`, `tag_id` |
| Master | `v2_status_definition` | `status_id` |
| Master | `v2_effect_definition` | `effect_id` |
| Master | `v2_item_effect_link` | `item_id`, `effect_id` |
| Master | `v2_skill_definition` | `skill_id` |
| Master | `v2_skill_effect_link` | `skill_id`, `effect_id` |
| Master | `v2_quest_definition` | `quest_id` |
| Master | `v2_quest_reward` | `quest_id`, `item_id` |
| Master | `v2_loot_table_entry` | `loot_table_id`, `item_id` |
| Runtime | `v2_entity_state` | `entity_id` |
| Runtime | `v2_transform_state` | `entity_id` |
| Runtime | `v2_world_state` | `id = 1` |
| Runtime | `v2_inventory_entry` | `instance_id` |
| Runtime | `v2_status_instance` | `instance_id` |
| Runtime | `v2_equipment_state` | `entity_id`, `slot_type` |
| Runtime | `v2_skill_state` | `entity_id`, `skill_id` |
| Runtime | `v2_quest_state` | `entity_id`, `quest_id` |
| Runtime | `v2_entity_relation` | `source_id`, `target_id`, `relation_type` |
| Runtime | `v2_party_member` | `party_id`, `entity_id` |
| Runtime | `v2_entity_attribute` | `entity_id`, `attribute_id` |
| 헤더 | `v2_artifact_meta` | BSON `_id = 1`, 기존 헤더 매핑 |

- 단일 키는 양수 BSON Int32를 `_id`와 키 필드에 각각 기록한다. 복합 키 구성 요소도 모두 양수 BSON Int32이며, `_id`는 기존 `DocumentMapper.CompositeId`를 재사용해 구성 순서대로 `InvariantCulture`의 10자리 ASCII 십진수를 연결한 BSON String으로 만든다. 예를 들어 `(1, 23)`은 `00000000010000000023`, `(12, 3)`은 `00000000120000000003`이다. 관계는 구성 요소 세 개를 쓰므로 30자리다. LiteDB의 `_id` 인덱스로 각 키를 유일하게 유지한다. [LiteDB BSON과 키](https://www.litedb.org/docs/data-structure/) · [LiteDB 인덱스](https://www.litedb.org/docs/indexes/)
- 항상 명시적인 `_id`와 `Insert`를 사용한다. 중복 키 검출을 자동 ID, `Upsert`, 마지막 값 덮어쓰기로 우회하지 않는다. 재개방 시 실제 키 필드로 `_id`를 다시 계산해 타입과 값을 검증한다. 복합 키 문자열은 `Ordinal`로 대조한다. 형식이 같은 다른 `_id`나 누락 필드도 거부한다.
- `v2_equipment_state`에 문서가 있을 때 보조 유니크 인덱스 `uq_instance_id`를 `$.instance_id`에 만든다. SQLite Relational의 `UNIQUE(instance_id)`와 같은 유일성을 보장하며, 장착자와 소유자 일치는 §4의 참조 검증이 담당한다. 재개방 시 `$indexes` 등 설치된 LiteDB 5.0.20의 읽기 가능한 메타데이터로 `_id`와 필수 보조 인덱스의 대상·표현식·유일성을 확인한다. 성능 실험용 인덱스와 질의 엔진 확장은 후속 단계에 둔다. [LiteDB 인덱스](https://www.litedb.org/docs/indexes/) · [LiteDB 시스템 컬렉션](https://www.litedb.org/docs/collections/)
- Manifest의 `PhysicalRecordCounts`는 **23개 모델명과 헤더를 합친 24개 항목**을 가진다. 행이 없는 컬렉션은 기존 LiteDB Document의 처리처럼 0건으로 기록한다. LiteDB가 물리적으로 생성하지 않은 컬렉션의 허용 여부는 헤더·WorldState의 단일 행 조건과 원본 모델별 건수 대조로 결정한다. 활성 데이터가 누락되면 검증에 실패한다. 허용 목록 밖의 사용자 컬렉션은 거부한다. 실제 물리 문서 합계는 `MasterTotal + RuntimeTotal + 1`이다. `RuntimeTotal`에 WorldState가 포함되고 보조 인덱스는 문서 건수에 포함되지 않는다. [LiteDB 컬렉션의 생성 동작](https://www.litedb.org/docs/collections/)

## 3. 타입과 역변환 경계

[RelationalMapper](../Assets/01.Scripts/Data/Mapping/RelationalMapper.cs)의 `DataTables`·`Columns`·`ToRows`·`FromRows`를 재사용하고 새 Mapper는 `행 ↔ BSON`과 `_id` 검증에 집중한다. Meta는 `DocumentMapper.HeaderDocument`·`HeaderFromDocuments`를 사용할 수 있다. JSON이나 `BsonMapper`의 암시적 변환 없이 BSON 토큰의 실제 타입을 검사한다. `FromRows`가 SQLite 읽기 형태를 기대하는 점을 고려해 타입 검사 이후 어댑터에서만 Int32를 `long`으로 확장하고 BSON Boolean을 `long` 0/1로 변환한다. [LiteDB BSON 타입](https://www.litedb.org/docs/data-structure/)

| 필드 | BSON 저장·검증 계약 |
| --- | --- |
| ID, enum, Tick을 제외한 정수 필드 | BSON Int32. Int64·Double·String의 암시적 변환을 거부한다. |
| `current_tick`, `int_value` | BSON Int64. 0이나 1도 Int64를 유지하며 `long.MinValue`·`long.MaxValue`를 그대로 왕복한다. |
| `is_alive` 및 속성 Boolean | `is_alive`는 BSON Boolean. `AttributeValueType.Boolean`의 `int_value`는 Canonical 계약의 Int64 0/1을 사용한다. |
| `pos_x`·`pos_y`·`pos_z`, `real_value` | 유한 BSON Double. 좌표의 Single→Double 확장과 손실 없는 Single 복원을 확인한다. Double의 최소 양수 `double.Epsilon`을 보존한다. 부호 있는 0의 해시 정규화는 Canonical 규칙을 따른다. |
| 문자열과 null | 명시적 BSON String 또는 필드 계약이 허용하는 BSON Null을 사용한다. 필수 키 누락과 명시적 null을 구별하고 `""`·공백·다국어·날짜 모양 문자열을 보존한다. 저장 전 잘못된 UTF-16을 거부한다. |
| `random_state` | 정확히 8바이트 little-endian BSON Binary. 상위 비트가 켜진 `ulong`도 그대로 복원한다. |

알 수 없는 키 및 중첩 BSON 객체·배열을 거부한다. 복원 시 읽은 BSON의 필드 계약과 키를 확인한 뒤 실제 행에서 Canonical 상태를 구성한다. 기존 SQLite·LiteDB Builder를 공통화할 필요는 없다. 모델별 물리 건수는 동일한 행 구조인 SQLite Relational의 기존 매핑을 기준으로 삼는다. 공유가 필요하면 엔진에 의존하지 않는 건수 매핑만 좁게 공유한다.

## 4. 참조 무결성과 발행 검증

- 관계는 참조 ID를 조회하는 애플리케이션 경로와 `CanonicalStateValidator`로 검증한다. `DbRef`나 중첩 문서에 기대지 않고 단일·복합 키로 연결한다. 공통 `Build`는 쓰기 전에 `CreateResult`를 통해 Canonical 상태를 검증하고, staging과 최종 파일의 `VerifyDb`에서 다시 검증한다. Builder 직접 쓰기·읽기 경계 테스트에서 논리 참조 검증을 우회해 발행 성공으로 간주하지 않는다. [공통 발행 검증](../Assets/01.Scripts/Builder/V2DatasetBuilder.cs) · [Canonical 검증기](../Assets/01.Scripts/Data/Canonical/CanonicalStateValidator.cs) · [LiteDB 컬렉션 간 참조](https://www.litedb.org/docs/dbref/)
- Master 링크는 ItemTag→Item, ItemEffectLink→Item/Effect, SkillEffectLink→Skill/Effect, QuestReward→Quest/Item, LootTableEntry→Item을 확인한다. `tag_id`는 정의된 enum이고, `loot_table_id`는 그룹 ID다.
- Runtime은 Entity→CharacterDefinition 및 타입 일치, Transform→Entity/Zone 및 Entity당 한 건, Inventory→Owner Entity/Item, Status→Entity/StatusDefinition, Skill·Quest→Entity와 각 정의, Relation→양쪽 Entity, PartyMember·EntityAttribute→Entity를 대조한다. PartyMember의 `party_id`는 그룹 ID이며, LootTable 예약 속성은 존재하는 그룹을 가리켜야 한다.
- Equipment의 `instance_id`는 인벤토리를 가리키고 `equipment.entity_id == inventory.owner_id`여야 한다. 같은 인벤토리의 다중 장착, 슬롯과 아이템 타입 불일치, 동일 `(EntityId, StatusId)`의 중첩 합산 초과를 검출한다. 참조는 실제 ID를 키로 조회하고 비연속 ID와 복합 키의 순서를 보존한다. WorldState의 다음 ID 카운터는 복원한 최댓값과 대조한다.
- 기존 LiteDB Document의 Direct 연결, 단일 트랜잭션, 배치 취소 지점, 커밋 후 체크포인트·연결 종료 패턴을 따른다. 쓰기 연결을 닫고 staging 및 최종 발행 위치를 각각 `ConnectionType.Direct`·`ReadOnly=true`로 다시 연다. Manifest 요청·버전·Shape·Format과 내부 헤더, 복원 불변 조건, 모델별 논리·실제 물리 건수와 DB 바이트, 원본/복원 해시를 공통 경로에서 검증한다. 발행 DB·Manifest 외 잠금·로그·staging 파일 처리는 기존 Builder 경로를 사용한다. [기존 LiteDB Document Builder](../Assets/01.Scripts/Builder/FormatBuilder/LiteDbV2FormatBuilder.cs) · [LiteDB 연결 옵션](https://www.litedb.org/docs/connection-string/)

## 5. 변경 대상

| 파일 | 작업 |
| --- | --- |
| `Assets/01.Scripts/Data/Mapping/LiteDbRelationalMapper.cs` | 관계형 행의 BSON 타입·키·역변환 |
| `Assets/01.Scripts/Builder/FormatBuilder/LiteDbRelationalV2FormatBuilder.cs` | 새 조합의 쓰기·인덱스·실제 파일 재개방 |
| `Assets/01.Scripts/Builder/V2DatasetBuilder.cs` | LiteDB Relational 등록 |
| `Assets/01.Scripts/Builder/Editor/V2DBGenerator.cs` | 기존 선택 흐름에 LiteDB Relational과 네 조합 안내 추가 |
| `Assets/01.Scripts/Editor/ResearchDataPhase32Validation.cs` | `RunPhase32` 배치 진입점과 회귀 검증 |
| `Assets/01.Scripts/Editor/ResearchDataPhase3Validation.cs`, `Assets/01.Scripts/Editor/ResearchDataPhase31Validation.cs` | 기존 `LiteDB × Relational` Unsupported 검사를 지원 검증으로 옮긴다. Phase 3.1 전체 선택 기대값을 네 조합으로 갱신한다. 기존 Fixture·언더플로·변조·발행 회귀를 보존한다. |

신규 Unity 파일의 `.meta`를 포함하고 기존 GUID는 보존한다. 기존 Mapper나 Builder에서 재사용을 위한 최소 변경이 필요하면 변경 파일과 기존 세 발행물에 영향이 없는 근거를 보고한다.

## 6. 완료 검증 및 인계

Seed 42 S100의 C1~C3 × FixedV1/WeightedV1에서 Canonical을 논리 요청당 한 번 생성해 네 조합에 전달한다. LiteDB Relational **6개 DB·Manifest**를 발행하고, 최종 파일을 다시 열어 네 조합의 DatasetId·Canonical State Hash·논리 건수를 대조한다. LiteDB Relational의 모델별 실제 물리 건수는 SQLite Relational과 같아야 한다. 아래 해시는 Phase 3.1에서 확인한 값이며, LiteDB Relational의 물리 문서 수는 새 구조의 예상값이다. 두 C1 요청은 분포가 달라 DatasetId가 다르고 상태 해시는 같다.

| Complexity | Distribution | 재개방 기대 Canonical State Hash | 물리 문서 수 |
| --- | --- | --- | ---: |
| C1 | FixedV1 | `f3de72b970464483e5360d365d2545ea314bce1ed4c47079026fb2aef558a22d` | 5,802 |
| C1 | WeightedV1 | `f3de72b970464483e5360d365d2545ea314bce1ed4c47079026fb2aef558a22d` | 5,802 |
| C2 | FixedV1 | `43654f353d956335fa3e0e392c15bbc8eebecefb03ab5fba5c11e50189da7acc` | 15,402 |
| C2 | WeightedV1 | `254d57b227b7f7925fa32da2bdf8d18784cc42c488f2a5c4fa48f5cb4e7b2787` | 15,259 |
| C3 | FixedV1 | `8e37e67c679a54620a0d4727f0f6810d80ab60509b8fca0b0280bb5aae8ecffd` | 23,652 |
| C3 | WeightedV1 | `afd90b167a633116b025608661077aa87bc100fc8b69bd0e868aa7600f8617ca` | 23,509 |

- **정상 파일과 fixture.** `ResearchDataValidation.BuildFixture`의 C1~C3와 Phase 3 `BoundaryFixture`를 직접 쓰기·닫기·새 읽기 연결로 검증한다. 비연속 ID·키 순서·소유자, Int64 경계·50억 Tick, 상위 비트 PRNG, 유한 실수·`double.Epsilon`, 정확한 좌표, false·null·빈 문자열·공백·유니코드 및 날짜 모양 문자열을 확인한다. 최종 파일에서 `FindById`로 실제 Entity와 복합 키 행을 읽고, 별도 컬렉션에서 Entity의 Inventory와 Equipment를 참조 키로 조회해 검증한다.
- **키·타입 오류.** 임시 DB의 LiteDB 컬렉션에 직접 삽입해 단일·복합 `_id` 중복과, 서로 다른 장비 `_id`에서 같은 `instance_id`를 쓰는 경우가 거부되는지 확인한다. 유효한 문서를 그대로 둔 채 필수 장비 인덱스를 삭제한 복제본은 재개방에서 거부해야 한다. 별도 복제본에서 `_id`/키 구성 요소 불일치, Int32→Int64 타입 변경, 누락 키, 잘못된 BLOB 길이, 예상 밖 컬렉션을 각각 검증한다.
- **참조·해시 오류.** 키가 올바른 복제본의 Entity 정의를 고아 참조로 바꾸거나, 장착 중인 인벤토리 항목의 소유자를 존재하는 다른 Entity로 바꾸면 각각 `MissingReference` 또는 `EquipmentOwner` 진단과 함께 `Validation`에 실패해야 한다. `attack`을 유효한 다른 값으로 바꿔 참조·타입·건수를 유지하면 `Hash` 실패가 나야 한다. Manifest Seed, 컬렉션 건수, DB 크기를 따로 바꿔 각 검증 지점도 확인한다. 파일 변조는 임시 복제본에만 수행한다.
- **발행·기존 경로 보호.** 쓰기 중 실패·취소, 발행 직전 취소, 최종 경로 충돌을 확인한다. 실패 후 부분 발행물·staging이 남지 않고 기존 충돌 파일은 바이트가 같아야 한다. V2 Editor에서 LiteDB + Relational 한 조합과 기존 세 조합을 각각 선택할 수 있어야 한다. 기존 A안/V1 소스는 Git으로, 발행된 V1·V2 파일은 작업 전후 경로·SHA-256 목록으로 대조한다.

격리된 Unity 6000.3.14f1에서 `-batchmode -nographics -projectPath <격리 프로젝트> -executeMethod <진입점> -logFile <로그>`로 아래 진입점을 각각 실행한다. 이전 통과 수는 비교 기준이며, 지원 조합 검사 변경에 따라 건수는 달라질 수 있다.

- `ResearchDataPhase32Validation.RunPhase32`
- `ResearchDataPhase31Validation.RunPhase31`
- `ResearchDataPhase3Validation.RunPhase3`
- `ResearchDataPhase2Validation.RunPhase2`
- `ResearchDataValidation.RunPhase1`

변경 파일, 실제 SQLite·LiteDB 비교에 사용한 조합, 새 6개 파일의 ID·재개방 해시·논리/물리 건수·DB 바이트, 배치별 로그·통과/실패·종료 코드, 보존 확인과 미실행 범위를 보고한다.
