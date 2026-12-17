# Claude Code 프롬프트 — Phase 3.5 LiteDB Sparse

아래 블록을 Claude Code에 붙여 넣는다.

```text
SQLiteMemoryEngine에서 Phase 3.5(LiteDB Sparse)만 구현하고 검증해 줘.

먼저 AGENTS.md, README.md, CLAUDE.md와 Git 작업 트리·인덱스를 확인해. Docs/RESEARCH_DATA_DESIGN.md §9.3~9.4, §16.3~16.5, §17, §19와 Docs/RESEARCH_DATA_PHASE_3_5_HANDOFF.md의 저장 계약, 기준 해시·건수, 완료 조건을 따라 줘.

1. LiteDbSparseV2FormatBuilder를 추가해 SparseMapper.ToSparse/FromSparse, 기존 22개 평면 BSON 모델·헤더 계약, 공통 V2DatasetBuilder.Build·VerifyPublished를 재사용해. v2_entity_state의 고정 필드는 그대로 두고, 그 문서에 필수 attributes BSON Document를 추가해. 속성 키는 a_ + 양의 Int32 ID의 ASCII 10자리 십진수야. 속성의 소유자는 상위 Entity 문서에서 결정하고, v2_entity_attribute 컬렉션은 만들지 마. C1·C2의 attributes는 빈 Document여야 해.
2. 가변 값의 실제 BSON 타입으로 Int64·유한 Double·String·Boolean만 받아. 부재와 0L·0d·false·빈 문자열을 구분하고, 명시적 null, 잘못된 타입·키 표기·대소문자 별칭·예상 밖 필드를 거부해. 기본 모델의 양수 단일 키와 복합 _id를 재계산해 대조하고, 각 컬렉션의 유니크 _id와 장비 uq_instance_id 인덱스를 확인해. 예약 키 5의 LootTable 참조, 기본 모델의 고아 참조와 장착 소유권은 SparseMapper와 Canonical 검증기로 확인해. 변경 가능한 스키마 참조를 새 공개 API로 내보내지 마.
3. LiteDB Direct 쓰기 연결에서 트랜잭션·명시적 Insert·커밋·체크포인트를 사용한 뒤 연결을 닫아. staging DB와 발행 DB를 새 읽기 전용 Direct 연결로 재개방하고 실제 BSON에서 복원한 Canonical의 해시를 직접 계산해. 헤더와 Manifest 요청·분포·모델별 논리/물리 건수·실제 DB 크기를 공통 검증으로 대조해. 물리 건수는 헤더와 기본 22개 컬렉션의 문서 수이고, EntityAttribute는 논리 건수에만 포함해.
4. 기존 V2 Builder와 V2 메뉴에 LiteDB × Sparse를 등록해. 전체 선택은 여섯 조합, LiteDB 전체는 세 조합, LiteDB + Sparse는 한 조합이어야 해. StorageSchemaVersion=1과 V2/LiteDB/Sparse/<Scale>/<DatasetId>/의 기존 V2 명명 규칙을 사용해. 이전 배치에서 SQLite·LiteDB Sparse 지원 여부와 선택 개수를 가정한 범위 검사만 맞추고 기존 저장·해시·스키마 회귀를 보존해.
5. Unity 6000.3.14f1에서 ResearchDataPhase35Validation.RunPhase35와 Phase 3.4·3.3·3.2·3.1·3·2·1 배치를 실행해. Seed 42 S100 C1~C3 × FixedV1/WeightedV1 여섯 파일을 임시 발행하고 별도 재개방해, 해시·논리 건수는 Phase 3.4 기준과 물리 문서 수는 지시서 기대값과 대조해. 수동·경계 fixture와 BSON·키·참조 오류, 값 변조 해시 실패, 취소·충돌을 실제 파일로 검증해.

검증 파일은 격리 프로젝트와 임시 출력 루트에서만 생성·변조해. 기존 A안, V1 메뉴·소스·데이터, Assets/StreamingAssets의 기존 V1·V2 발행 파일, 기존 다섯 저장 조합의 스키마·경로·버전, 사용자 스테이징을 보존해. Phase 3.6 이후, Seed 42 144개 전수 발행, 연구 기능과 병합은 진행하지 마.

변경 파일, BSON 구조·타입과 인덱스, 여섯 DatasetId·복원 해시·논리 및 물리 건수·DB 크기, 실패 검증 단계, 배치별 통과·실패·종료 코드·로그를 보고해. 기존 A안은 Git으로, V1·V2 발행 파일은 작업 전후 경로·SHA-256 목록으로 보존을 확인하고 중단해.
```
