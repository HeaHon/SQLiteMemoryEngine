# Claude Code 구현 지시서 — Phase 2 Canonical 데이터 생성

**Phase 2에서 끝낸다.** B안과 C안에서 공유할 결정론적 Canonical 초기 상태를 만들고, Phase 1 검증기로 데이터의 무결성을 확인한 뒤 논리 Dataset Manifest를 반환한다. Shape Mapper, 포맷 Builder, V2 파일 배치, Workload 및 벤치마크는 후속 Phase에 둔다. [V2 재설계 명세](RESEARCH_DATA_DESIGN.md) · [Phase 0 보고서](RESEARCH_DATA_PHASE_0.md) · [Phase 1 계약](RESEARCH_DATA_PHASE_1_HANDOFF.md)

## 1. 확인한 기준선과 수정 범위

Phase 1은 Unity `6000.3.14f1` 배치에서 **133건 통과, 실패 0건, 종료 코드 0**을 확인했다. C1/C2/C3 수동 fixture의 Master/Runtime 건수는 각각 `7/5`, `15/12`, `21/23`이고, 모델별 단일·복합 키와 비활성 모델의 빈 목록을 검증한다. 이 숫자는 수동 fixture의 건수다. Phase 2 생성 데이터의 예상 건수는 §4를 사용한다. Phase 2 착수 시 현재 작업 트리를 먼저 기록하고, Phase 1 신규 파일이 비교 기준 커밋에 아직 포함되지 않았다면 현재 파일을 기준으로 비교한다.

| 경로 | 추가할 책임 |
| --- | --- |
| `Assets/01.Scripts/Builder/CanonicalDataSpec.cs` | V2 논리 생성 요청과 지원 범위 검증 |
| `Assets/01.Scripts/Builder/CanonicalDataGenerator.cs` | Master/Runtime 생성, 기존 검증기 호출, 논리 Manifest 반환. 분포 로직은 필요한 만큼만 같은 파일 또는 `DataDistributionGenerator.cs`에 둔다. |
| `Assets/01.Scripts/Builder/DatasetManifest.cs` | 논리 Manifest와 JSON 내보내기. 기존 Newtonsoft.Json 의존성을 사용한다. |
| `Assets/01.Scripts/Data/Canonical/CanonicalStateHash.cs` | 정규화 상태 바이트와 SHA-256 |
| `Assets/01.Scripts/Editor/ResearchDataPhase2Validation.cs` | Phase 2 전용 Unity 배치 검증 및 임시 Manifest 왕복 검사 |

기존 Phase 1의 `CanonicalDataSet`, `MasterDataInput/MasterData`, `RuntimeData`, `CanonicalStateValidator`, `ResearchDataValidation.RunPhase1`을 재사용한다. `DataScale`과 `DataComplexity` enum은 기존 선언을 그대로 참조한다. 신규 파일과 해당 Unity `.meta`를 인계한다. 기존 A안 소스, V1 모델·생성기·등록·파일 경로, `Assets/StreamingAssets` 및 기존 `.meta`는 보호 범위다. 별도 패키지나 asmdef를 추가할 필요는 없다.

## 2. 생성 요청과 결정론

### 2.1 논리 생성 요청

| 필드 | 계약 |
| --- | --- |
| `RuntimeScale` | 기존 `DataScale`의 S100/S1K/S10K/S100K만 수락한다. 각각 Entity 100/1,000/10,000/100,000개를 정확히 생성한다. S1M과 미정의 enum 값은 생성 전에 오류로 보고한다. |
| `Complexity` | 기존 `DataComplexity`의 C1/C2/C3만 수락한다. 빠진 단계의 컬렉션은 빈 목록이다. |
| `MasterProfile` | 기본 `RuntimeDefaultV1` 한 종류로 시작한다. B/C에서 RuntimeScale과 무관하게 §4의 Master 수량을 유지한다. A안의 별도 MasterScale 구현은 Phase 8 범위다. |
| `DataSeed` | `int`, 기본값 42. 0과 음수도 지원하고 원래 32비트 패턴을 유지한다. |
| `DistributionProfile` | `FixedV1`과 `WeightedV1`. 비교 기본값은 `FixedV1`이다. 지원하지 않는 프로파일은 생성 전에 오류로 보고한다. |

`CanonicalDataGenerator.Generate(spec)`로 메모리에서 한 번 생성해 `CanonicalDataSet`과 그에 대응하는 `DatasetManifest`를 함께 얻는다. 요청과 결과에 Shape·Format·저장 경로나 WorkloadSeed를 요구하지 않는다. 향후 WorkloadSeed 기본값 100은 별도 작업 입력이다. 상태를 수정한 뒤에도 초기 Manifest가 새 상태를 대표하도록 자동 갱신하는 동작은 두지 않는다.

### 2.2 고정 PRNG와 분리된 스트림

- 64비트 상태 한 단어를 갖는 **SplitMix64**를 첫 버전으로 사용한다. `unchecked` 모듈러 연산에서 상태에 `0x9E3779B97F4A7C15UL`를 더한 다음, `Mix(z)`에서 `(z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL`, `(z ^ (z >> 27)) * 0x94D049BB133111EBUL`, `z ^ (z >> 31)` 순으로 적용한다. 상태 0에서 첫 두 출력은 `E220A8397B1DCDAF`, `6E789E6AA1B965F4`다.
- 논리 스트림의 초기 상태는 `Mix(((ulong)streamId << 32) | unchecked((uint)dataSeed))`다. 스트림 번호를 명시적으로 고정한다.

| 스트림 ID | 데이터 |
| --- | --- |
| 1, 2, 3 | 각각 C1 Master, C2 Master, C3 Master |
| 11, 12, 13 | 각각 C1 Runtime, C2 Runtime, C3 Runtime |
| 21 | 게임 초기 `WorldState.RandomState`. 생성 중 이 상태를 소비하지 않는다. |

- 정수 범위 샘플은 균등한 **하한 포함·상한 제외** 규칙을 쓴다. 폭을 양수 `ulong`으로 계산하고 `unchecked(0UL - bound) % bound`보다 작은 출력을 버린 후 모듈러를 적용한다. 셔플은 고정 방향의 Fisher–Yates와 같은 정수 샘플만 사용한다. 생성 순서는 엔티티/모델마다 명시적으로 고정한다.
- 같은 입력의 결과는 다른 데이터셋을 먼저 생성했는지, 생성 요청을 몇 번 호출했는지, 어떤 스레드·문화권에서 실행했는지에 영향을 받지 않아야 한다. 전역 난수, 런타임의 문자열 해시, Dictionary 열거 순서 및 현재 시간에 의존하는 값을 생성 규칙에서 제외한다. 이름에 넣는 숫자는 불변 문화권을 사용한다.
- 같은 Seed·Scale·프로파일에서 C2는 C1의 모든 기존 행과 값을, C3는 C2의 모든 기존 행과 값을 보존한다. `WorldState`는 Tick/Turn 0, 스트림 21의 초기 상태, 다음 Entity ID를 공통으로 유지한다. 상위 단계의 인벤토리/상태이상 카운터는 각 키 공간의 최댓값 + 1이 된다. 하위 단계 투영을 비교할 때 비활성 키 공간 카운터만 1로 정규화한다. 원본 상태 해시에는 실제 카운터를 모두 포함한다. Phase 1 수동 fixture의 고정 카운터는 그대로 둔다.
- 입력과 분포가 같은 경우 RuntimeScale을 바꿔도 같은 Complexity의 Master 건수와 내용은 유지한다. RuntimeScale 간 Runtime 접두 값 보존은 Phase 2의 비교 조건에 포함하지 않는다.

## 3. 생성 순서와 분포

1. **Master를 먼저 채운다.** 단일 키는 모델마다 1부터 연속 할당한다. 캐릭터 타입은 5종, 아이템 종류는 4종을 정의 ID 순서로 순환한다. 아이템 등급은 품질 등급별 2,500/1,250/750/400/100개 카드를 만들어 C1 Master 스트림에서 셔플한다. 두 프로파일의 공통 아이템 등급 분포다. 무기·방어구는 C2에서 효과 연결을 각각 1개 갖고, 아이템 태그는 기존 `ItemTagId` 중 하나를 선택한다. C3의 스킬·퀘스트에는 각 1개 효과 연결·보상 행을 둔다. LootTable 그룹 1~100은 서로 다른 아이템 3개씩과 양수 Weight를 갖는다. 참조 대상 목록을 정렬된 ID로 준비해 샘플링한다.
2. **C1 Entity/Transform을 1:1로 생성한다.** Entity ID는 1부터 N이며, CharacterDefinition·ZoneDefinition의 실존 ID를 선택한다. Phase 1의 EntityType 일치, HP/MP 범위, `IsAlive` 계약을 재사용한다. 수치가 필요한 항목은 한 곳에서 정수 범위 규칙을 확정한다. 예를 들어 `MaxHp/MaxMp`는 Definition의 기본값을 사용하고 현재량은 0부터 Max까지 표본을 뽑을 수 있다. 좌표는 정수 표본 `[-10000, 10000]`을 16으로 나눈 `float` 등 정확히 재현되는 간격을 사용한다.
3. **C2의 인벤토리·장비·상태이상을 채운다.** `FixedV1`은 엔티티당 인벤토리 12개다. `WeightedV1`은 §3.1의 크기 분포를 적용한다. 인벤토리가 하나 이상이면 첫 행에는 무기를 넣어 MainHand에, 두 개 이상이면 둘째 행에는 방어구를 넣어 Body에 장착한다. 나머지는 기존 아이템 ID에서 선택한다. 모든 아이템 수량은 양수, 내구도는 0~100이다. 상태이상은 엔티티당 서로 다른 정의에서 3개를 뽑고 초기 Stacks를 1로 둔다. RemainingTicks는 정의의 양수 DefaultDuration을 사용한다. Inventory/Status ID는 각각 1부터 엔티티 순으로 연속 할당한다.
4. **C3의 추가 상태를 채운다.** 엔티티당 고유 스킬 6개와 고유 퀘스트 3개를 실존하는 Master 목록에서 선택한다. 초기 퀘스트는 `InProgress`이며 목표 미만 진행량을 넣는다. Entity ID의 순환 순서로 다음 두 대상에 방향 관계를 생성해 자기 참조와 중복을 피한다. N의 절반을 고정 PRNG로 뽑아 최대 4인 파티로 그룹화하고 각 그룹 첫 멤버에 Leader를 부여한다. Entity당 Typed Attribute 8개를 생성하고, 키 1~4는 Integer/Real/Text/Boolean을 한 개씩 둔다. 나머지는 타입별 고유 키를 사용한다. Monster/Boss에는 예약 키 5를 포함해 기존 LootTable의 실제 그룹 ID를 Integer로 넣는다. 나머지 엔티티 타입에는 타입별 일반 키를 사용한다. 가변 속성의 수치 폭, false와 빈 문자열의 표현, 비활성 값 슬롯은 Phase 1 계약을 따른다.
5. **기존 검증기를 실행한 뒤 Manifest를 만든다.** `CanonicalStateValidator.Validate` 이슈가 하나라도 있으면 모델명·키·규칙을 포함한 오류로 실패시키고 결과를 발행하지 않는다. 성공 시 실제 카운트를 계산하고 Canonical 해시를 구한다. 생성은 한 번에 하나의 데이터셋을 생산하고, 검증용 전체 사본이나 대형 직렬화 문자열을 상시 보유하지 않는다.

### 3.1 가중 인벤토리 프로파일

`WeightedV1`은 엔티티 수 N의 10/40/40/9/1%를 각 구간에 정확히 배정하고, C2 Runtime 스트림에서 구간 목록을 셔플한다. 지원 Scale은 모두 100의 배수라 구간별 할당은 정수다. 각 구간 안의 크기는 균등 정수로 선택한다.

| 구간 | 소유자 비율 | 인벤토리 범위 |
| --- | ---: | ---: |
| Empty | 10% | 0 |
| Small | 40% | 1~8 |
| Normal | 40% | 9~20 |
| Large | 9% | 21~40 |
| Extreme | 1% | 41~100 |

가중 프로파일의 인벤토리 평균 기대값은 11.05개다. 개별 생성 결과는 Seed마다 달라지므로 Manifest에 총 건수·분포 구간별 실제 소유자 수·장착 수를 기록한다. 서로 다른 분포에서 C1만 생성하면 초기 상태 해시가 같을 수 있으며, 요청에 근거한 DatasetId로 프로파일을 구분한다.

## 4. 예상 건수와 명세 조정

Phase 1에는 MainHand·Body 두 슬롯만 있다. 명세 §10.2의 장비 목표 4개를 **이 구현의 `FixedV1`에서는 엔티티당 2개**로 조정한다. `WeightedV1`은 엔티티당 0~2개다. 이 결정을 생성 프로파일에 명시하고, Phase 1 키·enum·유효성 규칙을 변경하지 않는다. 원래 명세의 장비 4개를 연구 목표로 유지하려면 슬롯 모델 확장을 별도 결정한다.

| Complexity | Master 행 수 | Master 추가 구성 |
| --- | ---: | --- |
| C1 | 5,600 | 캐릭터 정의 500, 아이템 정의 5,000, 지역 정의 100 |
| C2 | 13,500 | C1 + 태그 5,000, 상태 정의 100, 효과 300, 아이템 효과 링크 2,500 |
| C3 | 19,800 | C2 + 스킬 1,000, 스킬 효과 링크 1,000, 퀘스트 2,000, 보상 2,000, LootTableEntry 300 |

| Scale | Entity/Transform 각각 | C1 Runtime | C2 Runtime 고정 | C3 Runtime 고정 |
| --- | ---: | ---: | ---: | ---: |
| S100 | 100 | 201 | 1,901 | 3,851 |
| S1K | 1,000 | 2,001 | 19,001 | 38,501 |
| S10K | 10,000 | 20,001 | 190,001 | 385,001 |
| S100K | 100,000 | 200,001 | 1,900,001 | 3,850,001 |

C1은 `2N + 1`, C2는 `19N + 1`, C3은 `38.5N + 1`이며 위 Runtime 합계는 WorldState 한 건을 포함한다. 명세 §10.3의 수치는 Master와 WorldState를 제외하고 장비 4개 목표를 사용한다. `WeightedV1` 합계는 고정 프로파일의 인벤토리·장비 건수를 실제 건수로 교체해 계산한다.

## 5. 논리 Manifest와 해시

### 5.1 Manifest 내용과 발행

| 필드 | 계약 |
| --- | --- |
| `DatasetId` | `v2-`와 논리 입력의 SHA-256 소문자 64자리 hex. 고정 도메인 태그 `SQLiteMemoryEngine.DatasetId.V1`, 스키마 버전, 생성기 버전, MasterProfile, RuntimeEntityCount, Complexity, DataSeed, DistributionProfile을 순서대로 기록한다. 숫자와 문자열의 인코딩은 §5.2와 같다. |
| `SchemaVersion`, `GeneratorVersion` | 스키마는 현재 Canonical의 2, 생성기 버전은 최초 `1`. 같은 요청에서 생성 결과가 바뀌는 알고리즘·스트림·분포 변경 시 생성기 버전을 올린다. |
| `DataSeed`, `RuntimeScale`, `RuntimeEntityCount`, `Complexity`, `MasterScale`, `DistributionProfile` | 유효성 검사를 통과한 논리 입력. `MasterScale`에는 `RuntimeDefaultV1` 프로파일 식별자를 사용한다. enum 식별자와 숫자 표현 규칙을 명시한다. |
| `LogicalRecordCounts` | 12개 Master 및 11개 Runtime 모델의 실제 건수. 비활성 모델도 0을 기록한다. Master/Runtime 소계와 WorldState 1 포함 여부가 명확해야 한다. |
| `DistributionSummary` | 실제 등급별 아이템 수, 적용 가능한 경우 인벤토리 구간별 소유자 수 및 인벤토리·장비 총합. C1의 인벤토리 구간은 해당 없음으로 표현한다. |
| `CanonicalStateHash`, `CanonicalHashFormatVersion` | 생성 결과 전체의 소문자 SHA-256 64자리 hex, 최초 정규화 형식 버전 1. 검증기, 매퍼, 후속 복구 검증이 같은 계약을 재사용할 수 있게 한다. |
| `Shape`, `Format`, `PhysicalRecordCounts`, `DataSourceSize` | Phase 2에서는 아직 물리 아티팩트가 없으므로 null. Phase 3에서 실제 저장 결과를 기록한다. |

`DatasetId`는 요청을, `CanonicalStateHash`는 데이터 내용을 식별한다. 물리 포맷·Shape와 파일명은 둘의 입력에 포함하지 않는다. Manifest 직렬화에 작업 시각·시스템 절대 경로·운영체제 정보 같은 가변 메타데이터를 넣지 않는다. 런타임에서는 생성 결과와 Manifest를 반환하고, JSON 내보내기 및 왕복 테스트는 호출자가 지정한 임시 디렉터리에서 검증한다. Phase 2에서 `StreamingAssets/V2`에 파일을 생성하는 경로는 열지 않는다.

### 5.2 Canonical State Hash 인코딩

- SHA-256에 해시 도메인 태그 `SQLiteMemoryEngine.CanonicalState.V1`, 형식 버전 `1`, 스키마 버전 `2`, Complexity, Master 섹션, Runtime 섹션을 차례로 입력한다. 명세의 모델 표 순서와 Phase 1 키 정의를 기준으로 모델 순서·숫자 태그·필드 순서를 구현에 명시한다. 각 모델은 태그, 행 수, 키 순으로 정렬된 행을 쓴다. 복합 키는 선언된 순서대로 비교하고 WorldState는 단일 행이다.
- ID·enum·`int`는 고정 32비트, `long/ulong`은 고정 64비트, Boolean은 0/1 한 바이트, 숫자 바이트 순서는 little-endian으로 고정한다. UTF-8 문자열은 32비트 **바이트 길이**와 본문을 쓰고 null 길이는 -1, 빈 문자열 길이는 0으로 기록한다. 길이와 태그를 사용해 필드 경계를 분명히 한다.
- `float`와 `double`은 각각 해당 폭의 IEEE 비트 패턴을 사용한다. NaN/무한대는 Phase 1 검증에서 거부하고, `-0`은 `+0`과 같은 상태로 해시한다. Attribute의 타입 태그와 모든 값 슬롯을 명시된 순서로 기록한다. 정규화 바이트는 SHA-256에 순차 전달한다.
- 해시 함수는 모델의 모든 논리 필드를 기록하고 `WorldState`의 PRNG 상태 전체와 모든 다음 ID를 포함한다. 반영하지 않는 필드는 물리 저장 정보와 생성 요청에만 있는 메타데이터다. 유일 키가 깨진 상태는 검증 실패로 다룬다. Phase 1 fixture의 문화권 고정 문자열 비교는 수동 테스트 표현으로 남긴다.

## 6. 구현 순서와 통과 기준

| 순서 | Unity 배치에서 확인할 기준 |
| --- | --- |
| 1. 입력·PRNG | 고정 출력 벡터, 양수·0·음수 Seed, 정수 범위 경계, 미정의 Scale·Complexity·프로파일 거부를 테스트한다. `S100`, `S1K`, `S10K`, `S100K`가 정확한 Entity 수로 변환되는지 확인한다. |
| 2. 생성·무결성 | S100에서 C1~C3와 두 프로파일을 실행한다. 모델별 건수·Entity/Transform 1:1·키 유일성과 FK·장착 및 만료 규칙·WorldState 카운터를 확인한다. `FixedV1`의 정확한 건수와 등급 5종 분포, `WeightedV1`의 정확한 구간 비율과 실제 크기 범위를 대조한다. |
| 3. 누적·재현성 | 독립 생성 호출에서 같은 입력의 Model 값, 해시, DatasetId가 일치한다. 호출 순서를 섞고 현재 문화권을 바꿔도 일치하며 원래 문화권은 복구한다. Seed 변경은 일반 B/C 케이스의 내용 및 DatasetId를 바꾼다. Complexity 증가 시 C1/C2 공통 레코드를 전체 필드로 대조하고, 비활성 카운터에는 §2 규칙을 적용한다. Scale이 바뀌어도 같은 Complexity의 Master 내용이 일치한다. |
| 4. 해시 검출력 | 목록 순서를 바꾸면 동일 해시다. 행 수를 유지한 채 유효한 스탯 값, 복합 키, Attribute 타입/값, WorldState PRNG 또는 다음 ID의 하나를 각각 바꾸면 해시가 바뀐다. `-0/+0`은 같고, 유효한 가변 속성 키의 부재와 false·0·빈 문자열은 서로 다른 상태로 검증한다. S100/C2와 S100/C3의 `FixedV1` 기준 해시를 확정해 버전이 바뀌지 않은 상태에서 회귀를 감지한다. |
| 5. Manifest | JSON으로 쓰고 다시 읽어 입력·논리 건수·해시 형식 버전·분포·null 물리 필드를 확인한다. 같은 요청의 DatasetId는 같고 Seed·Complexity·분포·Scale 중 하나가 바뀌면 다르다. 생성 실패의 경우 Manifest 파일 또는 완료 결과가 남지 않아야 한다. |
| 6. 대표 부하와 Phase 1 회귀 | S1K/C1과 S100K/C1을 한 번씩 생성해 정확한 건수를 확인한다. S10K/C2 기본 프로파일은 처음부터 두 번 생성해 결과와 해시를 대조한다. S100K/C3 같은 고복잡도 대규모 실행은 선택 부하로 남기고 실행 여부를 기록한다. 기존 Phase 1 배치를 같은 Unity 버전에서 재실행하여 133건 기준을 확인한다. |

Unity `6000.3.14f1`의 임시 복사본에서 아래 진입점을 각각 실행한다. V1 데이터가 포함된 원본 폴더에서는 생성 메뉴나 기존 벤치마크를 호출하지 않는다. 두 배치 모두 로그와 프로세스 종료 코드로 확인한다.

```text
Unity -batchmode -nographics -projectPath "<임시 프로젝트>" -executeMethod ResearchDataPhase2Validation.RunPhase2 -logFile "<Phase 2 로그>"
Unity -batchmode -nographics -projectPath "<임시 프로젝트>" -executeMethod ResearchDataValidation.RunPhase1 -logFile "<Phase 1 회귀 로그>"
```

**완료 보고.** 생성기·해시·Manifest 버전, 지원 Scale/Complexity/프로파일, S100과 S10K 실제 건수·해시, Unity 종료 코드와 통과·실패 건수를 기록한다. 작업 전후의 Git 상태로 기존 A/V1 소스 보호를 확인한다. 로컬 V1 생성물은 Git 추적 밖이므로 가능한 경우 파일 목록·SHA-256의 작업 전후 일치를 확인한다. 실행하지 못한 항목은 구분하고, Phase 1 스키마 변경이나 프로파일 변경이 필요하면 근거와 범위를 보고한다. Phase 3은 시작하지 않는다.
