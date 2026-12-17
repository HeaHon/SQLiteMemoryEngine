# Claude Code 프롬프트 — Phase 3.4 SQLite Sparse

아래 블록을 Claude Code에 붙여 넣는다.

```text
SQLiteMemoryEngine에서 Phase 3.4(SQLite Sparse)만 구현하고 검증해 줘.

먼저 AGENTS.md, README.md, CLAUDE.md와 Git 작업 트리·인덱스를 확인해. Docs/RESEARCH_DATA_DESIGN.md §9.3~9.4, §16.3~16.5, §17, §19와 Docs/RESEARCH_DATA_PHASE_3_4_HANDOFF.md의 DDL, 기준 해시 및 완료 조건을 따라 줘.

1. SqliteSparseV2FormatBuilder를 IV2FormatBuilder로 추가해. SparseMapper.ToSparse/FromSparse, 기존 SQLite 헤더·기본 22개 모델 DDL, 준비된 문장과 공통 Build·VerifyPublished 경로를 재사용해. 기본 모델은 관계형 스키마를 그대로 사용하고 SparseMapper의 기존 읽기 전용 스키마 API를 유지해.
2. 가변 속성을 STRICT v2_entity_attribute에 한 키 한 행으로 저장해. 양수 Int32 (entity_id, attribute_id) 복합 PK와 Entity FK를 두고 Integer/Real/Text/Boolean 태그 0/1/2/3에 따라 int_value/real_value/text_value/bool_value 중 한 열만 채워. 비활성 열은 SQL NULL, 활성 NULL은 오류야. 부재·0L·0d·false·빈 문자열을 구분해. 정확한 저장 타입, 유한 Real, 문자열 길이와 Unicode 및 예약 키 5의 LootTable 그룹 참조를 검증해. C1/C2 EAV는 빈 테이블이어야 하고, 일반 속성 유효성을 생성기 전용 키 목록에 묶지 마.
3. FK가 켜진 트랜잭션에서 쓰고 연결을 닫아. staging DB와 발행 DB를 각각 새 읽기 전용 연결로 열어 integrity_check·foreign_key_check를 실행하고 실제 스키마·행을 읽어. 유효한 행만 담겨 있어도 PK·FK·STRICT·CHECK가 빠진 파일은 거부해. 실제 행에서 새 Canonical을 만들고 해시를 다시 계산해 원본·Manifest·Phase 3.3 기준값과 대조해. 헤더, Manifest 요청·버전·분포, 모델별 논리 건수, 테이블별 물리 건수와 실제 DB 크기는 공통 검증을 사용해.
4. V2 Builder와 기존 V2 메뉴에 SQLite × Sparse만 등록해. StorageSchemaVersion은 1, 발행 경로는 V2/SQLite/Sparse/<Scale>/<DatasetId>/의 기존 V2 명명 규칙을 사용해. 전체 선택은 다섯 조합이고 LiteDB × Sparse는 Unsupported야. 기존 Phase 3.3·3.2·3.1·3 검증에서는 이 등록으로 달라진 지원 조합 검사만 갱신해.
5. Unity 6000.3.14f1에서는 ResearchDataPhase34Validation.RunPhase34와 Phase 3.3·3.2·3.1·3·2·1 회귀를 실행해. 새 배치에서 Seed 42 S100 C1~C3 × FixedV1/WeightedV1 여섯 DB를 임시 발행한 뒤 VerifyPublished로 다시 열어 해시·건수를 확인해. 수동·경계 fixture와 부재/0L/0d/false/빈 문자열, 제약이 빠진 실제 파일, 유효한 값만 바꾼 해시 실패, 취소·충돌도 검증해. 모든 시험용 생성과 변조는 격리 프로젝트와 임시 출력 루트에서만 수행해.

기존 A안과 V1 메뉴·소스·데이터, Assets/StreamingAssets의 기존 V1·V2 발행 파일, 기존 네 저장 조합의 스키마·경로·버전과 사용자 스테이징을 보존해. 실제 StreamingAssets에서 생성 메뉴를 실행하지 마. Phase 3.5 이후, 144개 전수 발행, 연구 기능 및 브랜치 병합은 진행하지 마.

변경 파일과 DDL, 여섯 DatasetId·복원 해시·논리/물리 건수·DB 크기, 실패 검증의 단계, 배치별 통과·실패·종료 코드·로그, 기존 파일의 전후 경로·SHA-256 대조와 미실행 항목을 보고하고 중단해.
```
