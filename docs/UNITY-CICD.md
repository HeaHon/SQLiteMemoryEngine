# Unity CI/CD 운영 프로필

대상: SQLiteMemoryEngine, Unity 6000.3.14f1, Windows x64 Player, Linux GameCI Editor.
기존 UPM 및 NuGetForUnity 패키지와 연구 코드를 유지한다.

## 데이터 정책
- StreamingAssets 생성 데이터는 Git/LFS에서 제외한다.
- CI 및 CD validate: S100, 모든 Shape/Complexity, SQLite Native/ORM 공유 파일, LiteDB, RocksDB.
- CD release: 동일한 활성 DB 포맷으로 S100/S1K/S10K/S100K 전체 생성.
- FlatBuffers, Raw Binary, MessagePack, JSON은 연구 README에서 보류된 비교군이므로 자동 배포에서 제외한다.
- Seed 42, MinChildren 0, MaxChildren 10. 생성 설정은 generation.json, 소스는 릴리스 태그, 라이브러리 버전은 해당 태그의 패키지 설정에 기록된다.
- 생성은 배치 빌드 훅에서만 실행하며 기존 데이터가 있으면 실패한다.
- CI는 성능 측정 없이 EditMode smoke test 및 Windows 빌드/데이터 파일 존재 검사를 수행한다.
- 기존 Assembly-CSharp를 유지하기 위해 테스트는 reflection을 사용한다. PlayMode 및 전체 DB 정합성 테스트는 후속 작업이다.
- EditorConfig 및 기존 MessagePack 분석기를 유지한다. 추가 Roslyn 분석기 및 강제 lint gate는 아직 도입하지 않는다.

## 배포
Release Please의 태그 및 SHA로 CD를 실행한다. 실행 파일 ZIP과 BenchmarkData ZIP을 같은 폴더에 풀면
SQLiteMemoryEngine_Data/StreamingAssets 경로가 복원된다. SHA256SUMS.txt로 두 ZIP을 확인한다.
CD validate는 소규모 데이터만 포함하며 GitHub Release에 게시하지 않는다.
CD 성공 이후 Sync Develop PR을 생성하고 필수 검사 통과 후 merge commit으로 자동 병합한다.

## 제약 및 복구
Linux SQLite Editor importer 활성화와 FlatBuffers Editor 파일 이동이 필요하다. 적용 스크립트가 수행한다.
GameCI 이미지, NuGet 자동 복원, Linux 네이티브 의존성, 빌드 훅 실행 시점은 실제 실행으로 검증하지 않았다.
기존 배포 자산과 다른 바이트가 생성되면 덮어쓰지 않고 실패한다. 동일 run의 artifact로 게시 작업만 재시도하는 것을 우선한다.
공통 문서의 일반 정책보다 이 프로젝트의 구체적 프로필이 우선한다.
