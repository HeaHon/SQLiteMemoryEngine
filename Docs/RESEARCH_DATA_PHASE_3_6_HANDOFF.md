# Phase 3.6 구현 지시서 — V2 데이터셋 생성 도구 확장

기준은 [RESEARCH_DATA_DESIGN.md](RESEARCH_DATA_DESIGN.md)의 §9.4, §16.5, §17.3~17.4 및 §19다. 먼저 [AGENTS.md](../AGENTS.md), [README.md](../README.md), [CLAUDE.md](../CLAUDE.md)와 Git 작업 트리·인덱스를 확인한다. Phase 3.5에서 SQLite와 LiteDB의 Relational·Document·Sparse 여섯 저장 조합을 검증했다. Seed 42 S100의 여섯 논리 요청은 여섯 저장 조합 모두에서 DatasetId·Canonical 해시·모델별 논리 건수가 일치했다. Unity `6000.3.14f1`의 Phase 3.5·3.4·3.3·3.2·3.1·3·2·1 기준 통과 수는 각각 183·166·105·143·152·253·177·133개이며 실패 0건, 종료 코드 0이다.

## 1. 작업 범위

- **Tools → Benchmark Data Generator V2...**의 선택과 실행 흐름을 확장한다. 기존 V2 생성 메뉴·데이터 경로, `V2DatasetBuilder.Build`, `V2DatasetBuilder.VerifyPublished`, `V2DatasetPath`와 여섯 포맷 Builder를 재사용한다. 네 규모와 두 분포를 포함한 전체 조합의 선택·발행·재개방 검증을 같은 실행 경로에서 처리할 수 있어야 한다.
- §17.3.1의 144개 계획은 파일 I/O 없이 검증한다. 실제 발행·재개방 테스트는 짧은 별도 임시 출력 루트와 격리 Unity 프로젝트에서 S100 부분 매트릭스로 수행한다. Seed 42의 144개 전수 실파일 발행·재개방과 S100K 부하 검증은 Phase 3.7에 둔다.
- 기존 A안, V1 `DBGenerator` 메뉴·생성기·조회·로드 및 `Assets/StreamingAssets`의 기존 V1·V2 파일과 `.meta`를 보존한다. Canonical 생성 규칙·해시·DatasetId·Manifest 필드와 여섯 저장 스키마 버전은 유지한다. 사용자 스테이징과 기존 GUID도 유지한다. 연구 기능 및 브랜치 병합은 범위 밖이다.

## 2. 선택·계획·버튼 동작

| 축 | 선택값 | 규칙 |
| --- | --- | --- |
| Format | SQLite, LiteDB | SQLite Native와 ORM은 SQLite 파일 하나를 공유한다. |
| Shape | Relational, Document, Sparse | `V2DBGenerator.SelectedStores`·`V2DatasetBuilder.IsSupported`로 지원 쌍을 계산한다. |
| Scale | S100, S1K, S10K, S100K | 기존 플래그를 유지한다. |
| Complexity | C1_Low, C2_Mid, C3_High | 기존 플래그를 유지한다. |
| Distribution | FixedV1, WeightedV1 | Editor용 플래그를 추가해 동시 선택을 허용한다. `DistributionProfile`은 계속 단일 논리 값이다. 기존 단일 선택 설정을 사용할 수 있으면 보존하고, 새 창 기본값은 FixedV1이다. |
| DataSeed | 기본 42, 사용자 지정 Int32 한 개 | 한 번의 실행은 현재 시드 한 값을 고정한다. |

- 전체 선택은 `2 × 3 × 4 × 3 × 2 = 144`개다. Scale당 36개, Format당 72개, 분포당 72개이며, 논리 요청은 `4 × 3 × 2 = 24`개다. 선택 건수는 `선택된 지원 저장 조합 수 × Scale 수 × Complexity 수 × Distribution 수`로 화면과 실행 계획에서 같은 로직을 사용한다. 선택 축 하나라도 비어 있으면 선택 실행 버튼을 비활성화한다.
- `Generate Selected`는 현재 선택과 시드를 복사해 실행한다. `Generate All`은 현재 시드에서 모든 축의 144개를 계획하며 기존 선택 상태는 보존한다. 화면에 각 실행의 실제 대상 수를 표시한다. `Verify Existing`은 현재 선택의 예상 경로를 검증하고 전체 선택 후에는 같은 기능으로 전체 144개를 검증할 수 있다. `전체 선택`과 `선택 초기화`는 분포에도 적용한다.
- 계획은 중복 없는 `(Format, Shape, Scale, Complexity, Distribution, Seed)` 항목과 예상 DatasetId·최종 경로를 담는다. `CanonicalDataGenerator.ComputeDatasetId(spec)`와 `V2DatasetPath.ArtifactDirectory`로 계산한다. `MasterProfile.RuntimeDefaultV1`은 고정한다. 동일 논리 요청은 포맷과 Shape에 관계없이 DatasetId를 공유하며, C1 FixedV1·WeightedV1은 상태 해시가 같아도 DatasetId와 경로가 다르다. 실행 순서를 결정론적으로 유지한다. 권장 순서는 Scale 오름차순, C1~C3, FixedV1→WeightedV1, SQLite→LiteDB, Relational→Document→Sparse다.
- 계획·실행 로직은 Editor GUI와 분리해 배치에서 직접 호출할 수 있게 한다. 실제 메뉴는 `Application.streamingAssetsPath`를, 배치는 자체 임시 루트를 넘긴다. `SelectedStores` 등 이전 배치 호출부는 호환을 유지한다.

## 3. 생성·재사용·기존 검증

| 실행과 대상 경로 상태 | 결과 및 처리 |
| --- | --- |
| 생성 실행에서 경로 없음 | `Build(canonical, spec, format, shape, outputRoot, token, onStage)`로 발행한다. `Build`의 최종 재개방 성공 후 `Created`를 기록한다. |
| 생성 실행에서 정확한 위치에 정상 발행물이 존재 | `VerifyPublished`로 DB·Manifest를 실제 읽기 전용 재개방한다. 요청·버전·상태를 새 Canonical 결과와 대조한 뒤 `Reused`를 기록한다. |
| 생성 실행에서 파일이 경로를 점유하거나 발행물 검증 실패 | `Conflict`와 경로·원인·실패 단계를 기록한다. 손상 파일, 누락된 Manifest, 버전 또는 해시 불일치도 기존 묶음을 보존한다. |
| `Verify Existing`에서 정상 발행물 | 생성 실행과 같은 재개방·비교 기준을 적용하고 `Verified`로 집계한다. 새 Canonical은 메모리에서만 만든다. |
| `Verify Existing`에서 경로 없음 또는 비정상 | 경로가 없으면 `Missing`, 점유 파일이면 `Conflict`, 기존 묶음 검증 실패면 `Failed`를 기록한다. DB, Manifest, 상위 디렉터리, staging을 생성하지 않는다. |

- 요청 일치의 기준은 Format·Shape·DatasetId, DataSeed·Scale·Entity 수·Complexity·MasterProfile·Distribution과 현재 `StorageSchemaVersion` 및 논리 버전이다. `VerifyPublished`의 헤더·참조·분포·초기 PRNG·모델별 논리/물리 건수·DB 크기 검증을 유지하고, 복원 상태의 `RestoredHash`를 선택 요청의 새 Canonical 해시와 대조한다. Manifest만 읽거나 DatasetId만 같다는 이유로 재사용을 승인하지 않는다. 출력 경로는 `<outputRoot>/V2/<Format>/<Shape>/<Scale>/<DatasetId>/GameData_V2_<Scale>_<Complexity>_<Shape>.{db,manifest.json}` 계약을 따른다.
- 하나의 `(Scale, Complexity, Seed, MasterProfile, Distribution)`에서 `CanonicalDataGenerator.Generate`를 최대 한 번 호출하고 같은 논리 결과를 해당 그룹의 저장 쌍에 전달한다. `Verify Existing`에서 그룹 전체가 누락이면 Canonical 계산 없이 `Missing`으로 끝낼 수 있다. 한 그룹과 한 재개방 결과만 메모리에 유지한다. 결과 목록에는 경로·DatasetId·해시·상태·단계 등 작은 메타데이터만 기록하고 `V2Artifact.Restored`는 각 항목 처리 후 보관하지 않는다.
- 조합 단위 오류는 해당 항목에 기록하고 다음 항목을 처리한다. 공통 Canonical 생성 오류는 그 그룹에서 작업을 필요로 하는 항목에만 `Failed`와 공통 원인을 기록한다. 누락은 서로 다른 조합의 실행을 막지 않는다. 손상 또는 충돌은 자동 교체·강제 덮어쓰기를 트리거하지 않는다.

## 4. 진행률·취소·충돌 보호

- 하나의 순차 실행을 사용한다. Unity 창이나 배치 진입점은 동일한 실행기를 호출한다. Editor의 Cancel 입력을 오래 걸리는 `Generate`·`Build`·`VerifyPublished` 중에도 받을 수 있어야 한다. 권장 방식은 단일 작업자에서 순차 실행하고 Editor 메인 스레드에서 진행 스냅샷·취소·완료를 처리하는 것이다. `EditorWindow`·`EditorUtility`·`AssetDatabase` 호출은 메인 스레드에 둔다. 포맷별 작업 병렬화와 엔진 내부 처리 변경은 필요하지 않다.
- 진행에는 `완료/전체`, 현재 Scale·Complexity·분포·시드·Format·Shape와 단계(예: Canonical 생성, 쓰기, 기존 재개방, 발행 확인)를 표시한다. 완료 수에는 `Created`·`Reused`·`Verified`·`Missing`·`Conflict`·`Failed`를 포함한다. 같은 조합의 삽입 콜백은 단계·상태만 갱신하며 건수를 늘리지 않는다. 취소 시 현재 항목 취소와 미시작 항목을 구분하고 완료 비율을 유지한다. 결과 합계와 계획 대상 수가 일치해야 한다.
- `CancellationToken`을 한 실행에 연결한다. 그룹 및 항목 시작 전, Canonical 생성 직후, `Build`의 단계·삽입 배치 콜백, 기존 재개방 직후와 다음 항목 시작 전에 확인한다. 작업자에서 취소가 접수되면 생성기나 읽기 호출은 현재 호출을 마칠 수 있다. 진행 상태에 취소 요청을 표시하고 다음 안전 지점에서 멈춘다. `OperationCanceledException`과 `V2BuildStage.Cancelled`를 실패로 세지 않는다. 그룹 공통 연산에서 멈추면 이후 항목을 `NotRun`, 항목 진행 중 멈추면 현재 항목을 `Cancelled`, 나머지를 `NotRun`으로 기록한다.
- 최종 디렉터리 이동 전 취소는 공통 Builder의 정리 경로를 써서 해당 실행의 staging만 제거한다. 이동이 끝났으면 현재 묶음의 최종 재개방 결과를 먼저 기록하고 이후 항목을 멈춘다. 앞서 발행해 검증을 마친 파일과 이미 존재했던 묶음을 보존한다. 취소 후 같은 선택으로 다시 실행하면 검증된 기존 항목을 재사용하고 누락만 생성한다.
- `Directory.Exists`·`File.Exists`는 분기용이다. 동시 목적지 경쟁의 판정은 `Build`의 `Conflict`와 staging→최종 폴더 이동을 신뢰한다. 그 사이 다른 실행이 발행했으면 새로 보이는 최종 폴더를 같은 요청으로 최대 한 번 읽기 전용 검증한다. 성공이면 `Reused`, 실패나 경로 점유 유지 또는 일시 부재는 `Conflict`로 기록한다. 경쟁에서 진 작업은 자기 staging만 정리한다.
- 실행 중 중복 시작을 막는다. 작업 중 창을 닫으면 취소를 요청하고 작업자가 종료될 때까지 실행 상태를 유지한다. 완료·실패·취소 뒤 진행 표시와 콜백 등록을 정리하고 토큰을 해제한다. AutoRefresh 중지를 사용하면 `finally`에서 짝을 맞추고, 새 파일을 발행한 경우에 한해 실행 후 `AssetDatabase.Refresh`한다. 검증 전용 실행은 보기 결과와 Console만 갱신한다.

## 5. 완료 검증

| 검증 | 통과 조건 |
| --- | --- |
| 전체 계획 | 디스크 쓰기 없이 144개 고유 최종 경로·24개 고유 DatasetId, 요청별 여섯 저장 쌍, 축별 집계와 결정론적 순서를 확인한다. 전 축 All, 부분 선택, 빈 축, 기본/사용자 시드, `Generate All`의 선택 상태 보존, C1 두 분포의 별도 경로를 확인한다. |
| 생성과 재사용 | S100/C2에서 두 분포 × 여섯 저장 쌍의 12개를 임시 발행해 실제 재개방한다. 논리 요청당 Canonical 생성 호출 1회, 조합별 DatasetId·해시·물리 건수를 확인한다. 같은 계획을 다시 실행하면 12개 모두 `Reused`, 기존 DB·Manifest의 경로와 SHA-256은 동일하다. |
| 검증 전용 | 정상·누락·점유 파일·손상·잘못된 요청을 확인한다. 같은 `spec`으로 유효한 필드 하나를 변경한 후 `CanonicalDataGenerator.CreateResult`와 `Build`로 임시 묶음을 만들면, 파일 내부는 일관돼 `VerifyPublished`를 통과하더라도 요청의 원본 Canonical 해시와 달라 `Verify Existing`에서 거부돼야 한다. 빈 출력 루트에서는 `Missing`만 반환하며 디렉터리나 파일을 만들지 않는다. |
| 충돌과 보존 | 최종 경로의 파일 점유, 검증 불가 디렉터리, 참조·버전·해시 불일치를 실제 복제본에서 확인한다. `Publish` 콜백에서 임시 루트의 두 쓰기를 맞춰 최종 이동 경쟁을 재현한다. 정확히 하나의 묶음과 해당 해시가 남으며 두 번째 요청은 검증 후 재사용 또는 명시적 충돌로 기록돼야 한다. staging과 기존 파일의 SHA-256을 점검한다. |
| 취소·진행·재시도 | 시작 전, 그룹 사이, 쓰기 배치, 발행 직전, 기존 재개방 경계에서 취소를 주입한다. 진행 수가 단조 증가하고 대상 수를 넘지 않으며, 상태 합계가 맞아야 한다. 소유 staging만 정리하고 기존 파일과 먼저 발행한 결과를 보존한다. 같은 계획 재실행에서 완료된 묶음은 재사용한다. |
| Editor 스모크 | 격리 프로젝트에서 실제 메뉴를 열어 두 분포 동시 선택, 화면의 조합 수, 세 버튼·실행 중 중복 시작 보호·Cancel·상태 요약을 확인한다. 실파일을 만드는 스모크는 작은 부분 선택에서 수행한다. 측정은 실제 실행한 범위로 기록한다. |

### 변경 대상과 인계

- `Assets/01.Scripts/Builder/Editor/V2DBGenerator.cs`에서 기존 V2 메뉴와 필터 UI를 확장한다. 순수 계획·실행 로직을 나눌 때는 같은 폴더에 소규모 파일을 추가하고, 기존 `SelectedStores`의 호출자와 편집기 전용 경계를 유지한다.
- `Assets/01.Scripts/Editor/ResearchDataPhase36Validation.cs`에 `ResearchDataPhase36Validation.RunPhase36`을 추가한다. 신규 스크립트의 `.meta`를 포함한다. 공통 Builder의 기존 경계를 사용하는 것을 기본으로 하며, 취소 체크포인트나 재사용 진단을 위해 수정한다면 기존 호출·정리 계약 및 여섯 조합의 회귀를 보존한다.
- Unity `6000.3.14f1`에서 새 배치와 §16.5의 Phase 3.5·3.4·3.3·3.2·3.1·3·2·1을 격리 프로젝트에서 실행한다.

```text
Unity -batchmode -nographics -projectPath "<격리 프로젝트>" -executeMethod ResearchDataPhase36Validation.RunPhase36 -logFile "<Phase 3.6 로그>"
```

변경 파일, 144개 계획 검증 결과와 실제 발행·재개방한 부분 조합, 조합별 상태·해시·건수, 취소·충돌·재시도 결과, 배치별 통과·실패·종료 코드와 로그 경로를 보고한다. 기존 A안 소스는 Git으로, 기존 V1·V2 파일과 `.meta`는 전후 경로·SHA-256 목록으로 대조한다. 미실행 항목을 기록하고 Phase 3.6에서 중단한다.
