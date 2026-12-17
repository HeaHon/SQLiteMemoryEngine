# Phase 3.7 구현 지시서 — V2 실파일 전수 검증 및 스키마 확정 준비

기준은 [RESEARCH_DATA_DESIGN.md](RESEARCH_DATA_DESIGN.md)의 §9.4, §16.3~16.5, §17.3~17.4, §19다. 작업 전 [AGENTS.md](../AGENTS.md), [README.md](../README.md), [CLAUDE.md](../CLAUDE.md), Git 작업 트리와 인덱스를 확인한다. Phase 3.6은 144개 고유 경로와 24개 DatasetId를 계획했고 Seed 42 S100/C2의 두 분포 × 여섯 저장 조합 12개를 실제 생성·재개방·재사용했다. Unity `6000.3.14f1`의 Phase 3.6·3.5·3.4·3.3·3.2·3.1·3·2·1 배치는 각각 86·183·166·105·143·152·253·177·133개 통과, 실패 0건, 종료 코드 0이었다.

부분 발행을 이어갈 때는 §19의 현재 발행·검증 결과에서 남은 항목을 확인한다. 프로젝트 `Assets/StreamingAssets/V2`의 기존 발행물은 읽기 전용 검증과 재사용 후보로 활용한다. `BuildAndVerify`로 다시 실행할 때는 별도의 짧은 출력 루트와 보고 경로를 지정한다.

## 1. 검증 대상과 실행 범위

| 축 | 값 |
| --- | --- |
| DataSeed / MasterProfile | `42` / `RuntimeDefaultV1` |
| Format | SQLite, LiteDB |
| Shape | Relational, Document, Sparse |
| Scale | S100, S1K, S10K, S100K |
| Complexity | C1_Low, C2_Mid, C3_High |
| Distribution | FixedV1, WeightedV1 |

- 총 24개 논리 요청과 요청당 여섯 저장 조합으로 **144개 실제 DB·Manifest 묶음**을 검증한다. Scale당 36개, Format당 72개, 분포당 72개다. SQLite Native와 ORM은 같은 물리 파일을 공유한다. `V2DatasetPlanner`와 `V2DatasetRunner`를 사용하고 새 포맷이나 연구 런타임을 추가하지 않는다. [V2 계획·실행기](../Assets/01.Scripts/Builder/Editor/V2DatasetRunner.cs)
- Unity 격리 프로젝트에서 실행하고, 충분한 저장 공간이 있는 짧은 명시적 `outputRoot`를 사용한다. `Assets/StreamingAssets`의 기존 V1·V2 및 `.meta`는 읽기 전용 후보로 취급한다. 결과물은 `<outputRoot>/V2/<Format>/<Shape>/<Scale>/<DatasetId>/`에 기존 `.db`·`.manifest.json` 명명으로 보관한다. 보고서와 로그는 묶음 디렉터리 밖에 두고, 검수와 개발자 확인까지 본체와 보고서를 유지한다. 상시 보관 위치와 Git 커밋은 별도 결정이다.
- 기존 A안과 V1 메뉴·V1/V2 발행물, 기존 Unity GUID와 사용자 스테이징을 보존한다. SchemaVersion·GeneratorVersion·CanonicalHashFormatVersion·DatasetId 규칙과 여섯 조합의 `StorageSchemaVersion=1`을 유지한다. 입출력 호환성이 깨지는 스키마 변경이 필요하면 재현 자료를 남기고 버전과 새 경로 결정이 필요한 항목으로 보고한다.
- 현재 단계의 완료 판정은 §6의 증적과 개발자 확인까지다. Phase 4 기능과 성능 벤치마크, 브랜치 병합은 범위 밖이다.

## 2. 전수 발행·재개방 및 재사용

1. 실행 전 144개의 고유 경로와 24개의 DatasetId를 확정한다. 시드와 모든 축을 실행 기록에 남긴다. 작은 Scale부터 순차 처리하고, 각 논리 요청마다 `CanonicalDataGenerator.Generate(spec)`로 독립된 기준 해시·논리 건수·분포를 한 번 구해 여섯 조합에 공유한다. 한 번에 한 요청의 Canonical과 한 조합의 복원 상태만 유지한다. 결과 수집기는 `V2Artifact.Restored` 대신 값과 경로만 보관한다.
2. 대상이 비어 있으면 기존 `V2DatasetBuilder.Build`로 발행한다. 쓰기 연결 종료 후 staging 읽기 전용 재개방과 최종 폴더 이동을 거친다. 발행물은 `VerifyPublished`로 실제 최종 DB와 Manifest를 새 연결에서 확인한다. 전수 검증 결과는 `Build` 직후 성공 표시나 입력 해시를 복사해 채우지 않는다. Phase 3.6 실행기를 사용한 별도의 최종 검증 패스로 입증해도 된다. [공통 발행 및 검증](../Assets/01.Scripts/Builder/V2DatasetBuilder.cs)
3. 최종 위치에 이미 있는 파일이나 기존 발행 위치에서 가져올 후보는 같은 요청·Format·Shape·DatasetId·`StorageSchemaVersion`에 매칭한다. 재개 전 실제 발행 목록을 확인하고 실파일 검증 결과로 재사용 가능 수를 확정한다. 최근 확인한 발행 현황은 설계 문서의 §19에 있다.
4. 재사용은 `VerifyPublished`에서 실제 복원한 Canonical 해시·모델별 논리 건수와 새로 만든 기준이 같을 때만 승인한다. DB 헤더, Manifest 요청·버전·분포, 초기 PRNG, 참조 무결성, 물리 건수, DB 크기, 파일 구성을 공통 검증으로 확인한다. 현재 출력 루트에 있는 정상 묶음은 바이트를 유지한다. 다른 루트의 정상 후보를 복사할 때는 DB·Manifest와 SHA-256을 대조하고, 같은 볼륨의 별도 staging에서 목적지가 비어 있는 경우에만 최종 경로로 이동한다. 복사한 최종본도 다시 검증한다. 원본 `.meta`와 원본 발행 파일은 보존한다.
5. 기존 위치의 손상·불일치 후보는 실패 원인을 기록하고 원본을 보존한다. 깨끗한 대상 경로가 비어 있으면 새 파일을 만들 수 있다. 대상 경로 자체가 충돌하면 해당 항목을 `Conflict`로 남기며 강제 교체하지 않는다. 중단 후 재개는 기존 통과 로그와 함께 파일을 다시 검증해 결정한다. 앞서 발행한 파일과 중단 시점의 실패·취소·미실행 상태는 유지한다.
6. 각 묶음에서 새 Canonical, 복원 Canonical, Manifest 및 DB 헤더의 상태 해시가 일치해야 한다. 같은 DatasetId의 여섯 조합에서 모델별 논리 건수와 분포도 일치해야 한다. 물리 건수는 각 Builder의 `ExpectedPhysicalCounts`로 테이블·컬렉션별 대조한다. Document의 하위 배열과 LiteDB Sparse의 동적 속성은 논리 건수에 반영한다. C1 FixedV1·WeightedV1은 해시가 같아도 DatasetId와 실제 경로가 다른 두 항목이다.

### 실행 결과와 재개 조건

- `(Seed, Format, Shape, Scale, Complexity, Distribution)`를 조합 키로 사용한다. 결과에는 DatasetId, 실행 ID, 발행 출처(이번 전수 검증에서 새로 발행 또는 기존 발행물 재사용), 최종 검증 상태(`Verified`·`Missing`·`Conflict`·`Failed`·`Cancelled`·`NotRun`), 원본 및 최종 경로, 스키마·생성기·해시 버전, 기대·복원 해시, 모델별 논리 및 테이블·컬렉션별 물리 건수, DB 바이트, DB·Manifest SHA-256, 검증 단계·오류·소요 시간과 로그 위치를 기록한다. 이미 완료한 파일을 재개 시 다시 검증해도 최초 발행 출처는 기록에 유지한다.
- 144개 키의 목록을 먼저 저장하고, 조합 종료 때마다 결과를 별도 보고 디렉터리에 남긴다. 긴 실행은 Scale 또는 논리 요청 단위 묶음으로 재개할 수 있다. 누적 성공 집계는 키로 중복을 제거하고, 최종 파일의 현재 검증 결과를 기준으로 갱신한다. 실패 원인과 당시 로그는 덮어쓰지 않는다.
- 실행 전에 Unity 버전, 호스트 OS·아키텍처, CPU·RAM, 파일 시스템과 여유 디스크, 저장 엔진 및 라이브러리 버전, 출력 루트, 소스 커밋과 작업 트리 상태를 기록한다. S10K 실측 크기를 참고해 S100K 대상과 staging에 필요한 여유 공간을 점검한다. 메모리·디스크가 부족하면 안전 지점에서 중단하고 성공한 파일, 실패 항목, 미실행 항목과 마지막 측정치를 남긴다. 자원 확보 후 같은 경로·버전·시드로 재개한다.

## 3. S100K 메모리 측정

**측정 대상은 S100K의 36개 저장 조합 전부다.** `Write`와 최종 파일의 별도 읽기 전용 재개방을 조합별로 기록한다. 재사용만 하면 실제 쓰기를 통과하지 않으므로, 동일 환경·버전·계획으로 이번 검증에서 얻은 쓰기 증적이 없으면 별도의 빈 측정 루트에 같은 요청을 한 번 발행해 쓰기 최대값을 얻는다. 측정용 묶음은 144개 집계에 중복 포함하지 않는다. 재사용한 원본은 그대로 둔다.

| 측정 구간 | 시작과 종료 |
| --- | --- |
| Canonical 기준 생성 | 새 요청의 `Generate` 호출 직전부터 반환까지. 요청 단위 메모리 기준으로 기록한다. |
| 저장 | `Build`의 첫 `Write` 진입부터 staging 파일이 닫히고 최초 `ReadBack`에 진입할 때까지. 반복되는 삽입 콜백은 같은 구간이다. |
| 최종 재개방 | 발행된 묶음을 별도 `VerifyPublished` 호출로 열기 직전부터 복원·검증이 끝날 때까지. 저장과 같은 조합 키로 기록한다. |

- 활성 구간을 표시한 채 별도 샘플러에서 대상 Unity 프로세스의 `Process.Refresh()` 후 `WorkingSet64`와 `PrivateMemorySize64`를 읽는다. 샘플 간격은 기본 100 ms로 두고 실제 간격, 샘플 수, 구간 시작·최대 관측·종료 바이트 및 최대 관측치와 시작값의 차이를 기록한다. 각 구간 양 끝에서도 값을 수집한다. Working Set은 상주 메모리이며 Private Bytes는 다른 프로세스와 공유할 수 없는 메모리다. 샘플링 최대값을 순간 최대값으로 단정하지 않는다. [WorkingSet64](https://learn.microsoft.com/en-us/dotnet/api/system.diagnostics.process.workingset64) · [PrivateMemorySize64](https://learn.microsoft.com/en-us/dotnet/api/system.diagnostics.process.privatememorysize64)
- 구간별 시작·최대·종료를 같은 PID에서 관찰하고, PID와 실행 ID를 함께 기록한다. 프로세스 수명 전체의 peak나 Editor 밖 다른 프로세스의 수치를 구간별 지표로 쓰지 않는다. `GC.GetTotalMemory(false)`를 추가로 기록할 경우 관리 힙 추정치로 표시한다. 강제 GC로 최대 관측치를 바꾸지 않는다. [관리 힙 추정 API](https://learn.microsoft.com/en-us/dotnet/api/system.gc.gettotalmemory)
- 기존 Canonical 한 그룹을 유지한 상태와 디스크 캐시·실행 순서가 측정값에 영향을 줄 수 있다. 병렬 저장을 피하고 측정 순서·실행 경계·시작값과 보존한 데이터 범위를 기록한다. 저장과 최종 재개방을 같은 결과 행에 연결한다. 샘플 부족·OOM·디스크 부족·프로세스 중단은 원인과 마지막 관측치를 남기고 측정 미완료로 표시한다.

## 4. 대표 상태 변경과 실패 복구

Seed 42 S100/C2/FixedV1의 정상 발행물 여섯 개를 각각 별도 임시 루트에 복제해 실행한다. 같은 살아 있는 Entity와 그 Entity의 실제 Inventory Instance를 Canonical에서 골라 ID를 고정한다. 성공 시 HP 조회 후 `CurrentHp`를 유효 범위에서 변경하고, `PosX`를 정확히 표현 가능한 다른 Single 값으로 바꾸며, `Quantity`를 1 증가시킨다. 실제 엔진에서 커밋 후 재개방해 세 값과 영향을 받은 행·문서의 키를 확인한다. 동일 변경을 적용한 Canonical 기준의 해시 및 모델별 건수와 비교한다.

| 저장 구조 | 변경 경로 |
| --- | --- |
| SQLite Relational·Sparse | `v2_entity_state`, `v2_transform_state`, `v2_inventory_entry`의 기존 키와 열을 사용한다. 참조 제약을 활성화한다. |
| SQLite Document | `v2_entities.payload`의 `stats`, `transform`, `inventory`에서 실제 Entity·Instance 키로 값을 찾고 JSON 구조와 타입을 유지한다. |
| LiteDB Relational·Sparse | 같은 모델별 평면 컬렉션에서 BSON `_id`와 소유자 키로 문서를 찾는다. |
| LiteDB Document | `v2_entities`의 BSON `stats`, `transform`, `inventory`에서 Entity `_id`와 `instance_id`로 값을 찾는다. |

- 실패 시나리오는 같은 초기 상태의 별도 복제본에서 시작한다. 하나의 엔진 트랜잭션에서 HP·좌표를 변경하고 트랜잭션 안에서 변경 적용을 확인한다. 다음 명령에 없는 Inventory Instance를 사용해 성공 건수 불일치로 의도적 실패를 발생시킨 뒤 트랜잭션을 롤백한다. 실제 재개방에서 HP·좌표·수량·모델별 건수·참조 무결성·Canonical 해시가 초기 상태와 일치해야 한다.
- 변경된 검사 복제본은 엔진별 읽기 경로와 `CanonicalStateValidator`를 사용해 역변환한다. 최초 발행 상태를 보증하는 헤더와 Manifest는 그대로 유지한다. 대표 변경 검사에서 원본 묶음의 물리 스키마와 헤더·Manifest·DB를 갱신하지 않는다. 원본 DB·Manifest 경로와 SHA-256을 검사 전후 대조한다. 시험 결과는 스키마 적합성으로 기록하고 Phase 4 워크로드와 성능 비교는 시작하지 않는다.

## 5. 구현 경계와 검증 실행

- 권장 신규 진입점은 `Assets/01.Scripts/Editor/ResearchDataPhase37Validation.cs`의 `ResearchDataPhase37Validation.RunPhase37`이다. 출력과 증적 경로, 실행 모드, 선택적 Scale 및 조합 필터를 배치 인자로 받고 실제 선택을 로그에 남긴다. `V2DatasetPlanner.All(..., 42)`와 기존 순차 실행으로 기본 매트릭스를 구성한다. `VerifyOnly`는 읽기 전용으로 전체 경로를 확인한다. 기존 V2 메뉴와 V1 호출부를 유지한다.
- 필요한 경우 진행·항목 결과 또는 측정 구간을 전달하는 작은 관찰 경계를 추가한다. 기존 Builder의 트랜잭션·staging·최종 이동·충돌·취소 규칙은 유지한다. OOM 같은 문제가 실제로 발생하면 단계·피크·루트와 재현 조합을 기록하고, 검증·스키마 계약을 유지하는 최소 변경으로 복구한다. 요청 규모를 줄이거나 해시·참조 검사를 생략한 결과는 완료 증적으로 사용하지 않는다.
- 아래는 전체 발행 및 검증 실행 예시다. 배치 진입점에서 로그와 보고서를 닫은 뒤 `EditorApplication.Exit`으로 결과 코드를 반환한다. 전체 실행은 완료 기준에 해당하는 자동 검증을 모두 통과하면 0을 반환한다. 조합 일부만 선택한 실행이 성공하면 그 범위의 성공으로 기록한다. 스키마 적합성, 보존 검증과 Phase 3.6·3.5·3.4·3.3·3.2·3.1·3·2·1 회귀도 Unity `6000.3.14f1` 격리 프로젝트에서 실행한다.

```text
Unity -batchmode -nographics -projectPath "<격리 프로젝트>" -executeMethod ResearchDataPhase37Validation.RunPhase37 -sme37Mode BuildAndVerify -sme37OutputRoot "<짧은 작업 루트>" -sme37ReportRoot "<별도 증적 경로>" -logFile "<Phase 3.7 로그>"
```

## 6. 완료 판정과 인계

1. 144개 고유 계획 키에서 각각 1개의 실제 DB·Manifest 묶음을 찾아 최종 재개방 검증을 통과한다. 새 발행·검증된 재사용 합계는 144다. `Missing`, `Conflict`, `Failed`, `Cancelled`, `NotRun` 또는 검증되지 않은 파일은 성공 집계에 포함하지 않는다.
2. 24개 DatasetId 각각에 저장 조합 여섯 개가 완비되고 원본·복원 해시, 모델별 논리 건수·분포가 모두 일치한다. 물리 건수·파일 크기·스키마 버전·참조 무결성·실파일 해시 증적이 각 항목에 있다.
3. S100K 36개 조합의 쓰기와 재개방 최대 관측값, 구간·환경·측정 상태가 기록돼 있다. 소규모 C2 대표 변경과 강제 실패 복구는 여섯 조합에서 성공하고, Unity 컴파일과 Phase 1~3.6 회귀를 모두 통과한다. 취소·충돌·재시도 및 기존 A안·V1·V2 파일 보존 증적도 확보한다.
4. 결과 경로·조합별 증적과 미검증 항목, 변경된 코드 및 실행 환경을 보고한다. 자원 제약이나 검증 실패가 남으면 Phase 3.7은 미완료이며 재개 방법과 남은 범위를 기재한다. 결과를 [RESEARCH_DATA_DESIGN.md](RESEARCH_DATA_DESIGN.md)에 기록하고 개발자 확인을 받아 스키마 확정 상태를 갱신한다. Phase 4 착수는 별도 요청을 기다린다.
