# Graph Report - SQLiteMemoryEngine  (2026-12-22)

## Corpus Check
- cluster-only mode — file stats not available

## Summary
- 3858 nodes · 11666 edges · 140 communities (123 shown, 17 thin omitted)
- Extraction: 87% EXTRACTED · 13% INFERRED · 0% AMBIGUOUS · INFERRED: 1527 edges (avg confidence: 0.82)
- Token cost: 0 input · 0 output

## Graph Freshness
- Built from commit: `377d6618`
- Run `git rev-parse HEAD` and compare to check if the graph is stale.
- Run `graphify update .` after code changes (no API cost).

## Community Hubs (Navigation)
- SqliteNativeConnection
- BenchmarkQueryLogEntry
- RawBinaryQueryEngine
- IDataLoader
- QuerySpec
- BenchmarkGenerationRequest
- BenchmarkRuntimeUI
- Dictionary
- QuerySpecParser.Parse
- BenchmarkBulkLoadLogEntry
- com.unity.modules.imgui@1.0.0
- dependencies
- LiteDbQueryEngine
- com.unity.modules.unitywebrequest@1.0.0
- DocInventoryItem_C3
- dependencies
- system
- ResearchDataPhase37Validation
- com.unity.modules.audio@1.0.0
- SqliteSessionBase
- RocksDbQueryEngine
- ResearchDataPhase33Validation
- Ctx
- V2DatasetBuilder.VerifyPublished
- RelationalBulkLoadModule.RelationalBulkLoadModule
- com.unity.render-pipelines.core
- DataShape
- QueryComparison
- com.unity.modules.androidjni
- FormatBuilderBase
- SqliteORMQueryEngine.SqliteORMQueryEngine
- V2DBGenerator
- com.unity.mathematics@1.2.1
- BenchmarkDataGenerator
- BenchmarkTestManager
- RelMasterItem_C2
- DocCharacter_C2
- RelMasterItem_C1
- CollectionSession
- DocumentMapper.FromDocuments
- RocksDbFormatBuilder
- com.unity.modules.physics@1.0.0
- com.unity.modules.imageconversion
- BenchmarkProgressStage
- LiteDbFormatBuilder
- SqliteFormatBuilder
- SqliteV2FormatBuilder
- ResearchDataPhase35Validation
- StatusDefinition
- DataComplexity
- com.unity.ext.nunit
- DataScale
- DocItem_C1
- com.unity.modules.ai@1.0.0
- com.unity.modules.ui@1.0.0
- SqlDocCharRow_C3
- com.unity.modules.physics2d
- ResearchDataPhase34Validation
- CanonicalHashWriter
- CanonicalDataSet
- HotResult
- SparseEventLog_C3
- SqliteRelationC3Row
- JObject
- SqliteDocumentMapper
- DistributionProfile
- SqlDocInvRow_C2
- SqlDocInvRow_C3
- SqlDocItemRow_C1
- IColdStore
- MasterDataInput
- ResearchDataPhase36Validation
- DataComplexity
- CanonicalDataGenerator.SummarizeDistribution
- DocumentUnwindHelper.Unwind
- ResearchDataPhase3Validation.RunIntegrity
- com.cysharp.unitask
- com.github-glitchenzo.nugetforunity
- com.unity.collab-proxy
- jillejr.newtonsoft.json-for-unity
- RelationalMapper.FromRows
- SqlSparseEventRow_C3
- MasterData
- MasterDataModels.cs
- LiteDbSessionBase
- BsonDocument
- RelationalTable
- ResearchDataValidation.RunNegative
- ResearchDataPhase2Validation
- V2BuildStage
- CharacterDefinition
- Kind
- SkillDefinition
- SqliteNativeSession
- ZoneDefinition
- OptimizedCollectionSession
- Kind
- ResearchSandboxController
- SqliteOrmSession
- List
- ResearchCPhase6Validation
- Func
- MQuery
- com.unity.modules.wind
- CheckpointHistory
- QuestProgressState
- LiteDbDocumentSession
- ResearchBPhase4Validation
- LiteDbFlatSession
- MasterAttributeFixture
- ResearchDataPhase37Validation.RunPhase37
- ResearchCPhase6Validation.VerifySaveLoad
- MTable
- QueryResult
- TraceCommand
- ValidationRule
- ColdOp
- HistoryStrategy
- MResult
- MWide
- SqliteNativeQueryEngine
- ResearchBPhase5Validation.VerifyContractFixture
- HotOp
- MKind
- SqliteSnapshotStrategy
- BenchmarkTestManager.ExecuteSessionAndPrintAsync
- SqliteChangeLogStrategy
- MemorySampler
- StrategyCatalog.Create
- BenchmarkRunner.MeasureQuerySession
- MasterQuerySession
- MType
- MReference.Run
- CanonicalStateHash.Compute
- AttributeValueType
- WorldTurn.Read
- PartyRole
- RelationType
- SlotType

## God Nodes (most connected - your core abstractions)
1. `HotResult` - 158 edges
2. `CanonicalDataSet` - 123 edges
3. `CollectionSession` - 104 edges
4. `OptimizedCollectionSession` - 96 edges
5. `QuerySpec` - 86 edges
6. `SqliteSessionBase` - 83 edges
7. `QueryResult` - 76 edges
8. `LiteDbSessionBase` - 72 edges
9. `HotPathSession` - 68 edges
10. `ResearchDataPhase37Validation` - 65 edges

## Surprising Connections (you probably didn't know these)
- `SqliteNativeLoader` --references--> `SqliteNativeConnection`  [EXTRACTED]
  Assets/01.Scripts/Bulk Loading/DataLoaders.cs → Assets/01.Scripts/Util/SqliteNativeConnection.cs
- `SqliteNativeQueryEngine` --references--> `SqliteNativeConnection`  [EXTRACTED]
  Assets/01.Scripts/Query/QueryEngines/SqliteNativeQueryEngine.cs → Assets/01.Scripts/Util/SqliteNativeConnection.cs
- `ResearchCPhase6Validation` --references--> `V2StorageFormat`  [EXTRACTED]
  Assets/01.Scripts/Editor/ResearchCPhase6Validation.cs → Assets/01.Scripts/Builder/V2DatasetBuilder.cs
- `EngineSpec` --references--> `HotPathSession`  [EXTRACTED]
  Assets/01.Scripts/Editor/ResearchCPhase6Validation.cs → Assets/01.Scripts/ResearchB/HotPathSession.cs
- `UncommittedScenario` --references--> `TraceCommand`  [EXTRACTED]
  Assets/01.Scripts/ResearchC/ResearchCWorkload.cs → Assets/01.Scripts/ResearchB/MixedPathWorkload.cs

## Import Cycles
- None detected.

## Communities (140 total, 17 thin omitted)

### Community 0 - "SqliteNativeConnection"
Cohesion: 0.16
Nodes (3): SqliteNativeConnection, IsOpen, LastError

### Community 1 - "BenchmarkQueryLogEntry"
Cohesion: 0.03
Nodes (58): BenchmarkQueryLogEntry, AllocatedBytesPerOp, AllocationMeasurementNote, AllocationMeasurementSupported, AverageMs, BaselineEngine, Complexity, ComplexityLevel (+50 more)

### Community 2 - "RawBinaryQueryEngine"
Cohesion: 0.15
Nodes (10): RawBinaryQueryEngine, BinaryCursor, Position, FormatName, TableIndex, QueryPredicate, Comparison, Expression (+2 more)

### Community 3 - "IDataLoader"
Cohesion: 0.08
Nodes (22): IDataLoader, FormatName, FlatBuffersLoader, FormatName, FlatBuffersQueryLoader, FormatName, JsonFileLoader, FormatName (+14 more)

### Community 4 - "QuerySpec"
Cohesion: 0.07
Nodes (27): SqliteOrmQueryLoader, FormatName, IQueryBenchmarkSession, FormatName, IQueryEngine, FormatName, SqliteORMQueryEngine, FormatName (+19 more)

### Community 5 - "BenchmarkGenerationRequest"
Cohesion: 0.06
Nodes (29): TargetComplexity, All, C1_Low, C2_Mid, C3_High, None, TargetScale, All (+21 more)

### Community 8 - "QuerySpecParser.Parse"
Cohesion: 0.09
Nodes (20): QueryJoin, Alias, IsLeftJoin, LeftExpression, RightExpression, Table, QueryOperation, PartialFieldAccess (+12 more)

### Community 9 - "BenchmarkBulkLoadLogEntry"
Cohesion: 0.06
Nodes (32): BenchmarkBulkLoadLogEntry, AllocationMeasurementNote, AllocationMeasurementSupported, CollectionCount, CollectionCountGen0, CollectionCountGen1, CollectionCountGen2, Complexity (+24 more)

### Community 10 - "com.unity.modules.imgui@1.0.0"
Cohesion: 0.06
Nodes (32): dependencies, depth, source, url, version, dependencies, depth, source (+24 more)

### Community 11 - "dependencies"
Cohesion: 0.06
Nodes (42): dependencies, depth, source, version, dependencies, depth, source, version (+34 more)

### Community 12 - "LiteDbQueryEngine"
Cohesion: 0.15
Nodes (3): LiteDbQueryEngine, FormatName, QueryRuntime

### Community 13 - "com.unity.modules.unitywebrequest@1.0.0"
Cohesion: 0.09
Nodes (25): dependencies, depth, source, version, dependencies, depth, source, version (+17 more)

### Community 14 - "DocInventoryItem_C3"
Cohesion: 0.09
Nodes (23): DocCharacter_C3, character_id, guild_id, inventories, name, DocDataSet_C3, users, DocEffect_C3 (+15 more)

### Community 15 - "dependencies"
Cohesion: 0.04
Nodes (93): dependencies, com.cysharp.unitask@https://github.com/Cysharp/UniTask.gi..., com.github-glitchenzo.nugetforunity@https://github.com/GlitchEnzo/NuGetFo..., com.unity.ai.navigation@2.0.12, com.unity.collab-proxy@2.12.4, com.unity.ide.rider@3.0.39, com.unity.ide.visualstudio@2.0.26, com.unity.inputsystem@1.19.0 (+85 more)

### Community 16 - "system"
Cohesion: 0.05
Nodes (46): SqliteDocRelationC1Row, item_id, name, tag_name, SqliteDocRelationC2Row, character_id, instance_id, item_name (+38 more)

### Community 17 - "ResearchDataPhase37Validation"
Cohesion: 0.14
Nodes (14): CanonicalGenerationResult, DataSet, Manifest, V2PlanItem, Label, ResearchDataPhase37Validation, BatchCancellation, Token (+6 more)

### Community 18 - "com.unity.modules.audio@1.0.0"
Cohesion: 0.08
Nodes (28): com.unity.modules.animation@1.0.0, com.unity.modules.animation, dependencies, depth, source, version, dependencies, depth (+20 more)

### Community 19 - "SqliteSessionBase"
Cohesion: 0.05
Nodes (17): ColdRow, A, B, C, D, E, F, G (+9 more)

### Community 20 - "RocksDbQueryEngine"
Cohesion: 0.15
Nodes (5): RocksDbQueryEngine, FormatName, TableDescriptor, BinaryDecoder, KeyPrefix

### Community 21 - "ResearchDataPhase33Validation"
Cohesion: 0.10
Nodes (18): LiteDbSparseMapper, AllCollections, SparseAttributeValue, Value, ValueType, SparseDataSet, AttributeCount, SparseMapper (+10 more)

### Community 22 - "Ctx"
Cohesion: 0.24
Nodes (6): Ctx, ValidationIssue, Key, Kind, Message, Rule

### Community 23 - "V2DatasetBuilder.VerifyPublished"
Cohesion: 0.10
Nodes (28): LiteDbRelationalV2FormatBuilder, Format, Shape, LiteDbSparseV2FormatBuilder, Format, Shape, LiteDbV2FormatBuilder, Format (+20 more)

### Community 24 - "RelationalBulkLoadModule.RelationalBulkLoadModule"
Cohesion: 0.10
Nodes (26): RelDataSet_C3, RelItemEffectLink_C3, effect_id, item_id, RelMasterEffect_C3, effect_id, effect_type, value (+18 more)

### Community 25 - "com.unity.render-pipelines.core"
Cohesion: 0.07
Nodes (29): depth, source, version, dependencies, depth, source, version, dependencies (+21 more)

### Community 26 - "DataShape"
Cohesion: 0.07
Nodes (37): DataShape, Document, Relational, Sparse, TargetFormat, All, FlatBuffers, JSON (+29 more)

### Community 27 - "QueryComparison"
Cohesion: 0.29
Nodes (7): QueryComparison, Equal, GreaterThan, GreaterThanOrEqual, LessThan, LessThanOrEqual, NotEqual

### Community 28 - "com.unity.modules.androidjni"
Cohesion: 0.40
Nodes (5): dependencies, depth, source, version, com.unity.modules.androidjni

### Community 29 - "FormatBuilderBase"
Cohesion: 0.05
Nodes (25): BenchmarkDataSpec, BaseFileName, Complexity, ComplexityStr, Count, MaxChildrenPerEntity, MinChildrenPerEntity, Scale (+17 more)

### Community 30 - "SqliteORMQueryEngine.SqliteORMQueryEngine"
Cohesion: 0.06
Nodes (29): SqliteDocCharC2Row, character_id, cur_hp, level, name, SqliteDocItemC1Row, atk, item_id (+21 more)

### Community 31 - "V2DBGenerator"
Cohesion: 0.08
Nodes (24): V2DBGenerator, ActiveRun, Distributions, All, FixedV1, None, WeightedV1, Formats (+16 more)

### Community 32 - "com.unity.mathematics@1.2.1"
Cohesion: 0.05
Nodes (39): dependencies, depth, source, url, version, dependencies, dependencies, depth (+31 more)

### Community 33 - "BenchmarkDataGenerator"
Cohesion: 0.19
Nodes (6): BenchmarkDataGenerator, IDataFormatBuilder, FormatName, IsLegacyFormat, IDataSetGenerator, Shape

### Community 34 - "BenchmarkTestManager"
Cohesion: 0.13
Nodes (7): BenchmarkProgress, ThreadSafeBenchmarkProgress, EngineCount, EngineIndex, EngineName, BenchmarkTestManager, VerificationState

### Community 35 - "RelMasterItem_C2"
Cohesion: 0.10
Nodes (24): RelDataSet_C2, RelItemTag_C2, item_id, tag_name, RelMasterItem_C2, base_atk, item_code, item_id (+16 more)

### Community 36 - "DocCharacter_C2"
Cohesion: 0.14
Nodes (15): DocCharacter_C2, character_id, cur_hp, inventories, level, name, DocDataSet_C2, characters (+7 more)

### Community 37 - "RelMasterItem_C1"
Cohesion: 0.14
Nodes (15): RelDataSet_C1, RelMasterItem_C1, atk, item_id, item_type, name, price, rarity (+7 more)

### Community 38 - "CollectionSession"
Cohesion: 0.04
Nodes (3): CollectionSession, Engine, Shape

### Community 39 - "DocumentMapper.FromDocuments"
Cohesion: 0.20
Nodes (15): EntityAttribute, EntityRelation, EntityState, EquipmentState, InventoryEntry, PartyMember, QuestState, RuntimeData (+7 more)

### Community 41 - "com.unity.modules.physics@1.0.0"
Cohesion: 0.06
Nodes (32): depth, source, url, version, dependencies, depth, source, version (+24 more)

### Community 42 - "com.unity.modules.imageconversion"
Cohesion: 0.13
Nodes (15): dependencies, depth, source, version, dependencies, depth, source, version (+7 more)

### Community 43 - "BenchmarkProgressStage"
Cohesion: 0.22
Nodes (9): BenchmarkProgressStage, Canceled, Completed, Failed, Finalizing, Measurement, Preparing, Verification (+1 more)

### Community 44 - "LiteDbFormatBuilder"
Cohesion: 0.10
Nodes (17): LiteDbFormatBuilder, FormatName, SparseDataSet_C1, items, SparseDataSet_C2, entities, SparseEntity_C2, category (+9 more)

### Community 45 - "SqliteFormatBuilder"
Cohesion: 0.05
Nodes (42): SqliteFormatBuilder, FormatName, SqlDocCharRow_C2, character_id, cur_hp, level, name, SqlDocEffRow_C3 (+34 more)

### Community 46 - "SqliteV2FormatBuilder"
Cohesion: 0.14
Nodes (5): LogicalRecordCounts, SqliteV2FormatBuilder, Format, Shape, V2ReadBack

### Community 48 - "StatusDefinition"
Cohesion: 0.25
Nodes (8): StatusDefinition, DefaultDuration, MaxStacks, StatusId, StatusType, StatusType, Buff, Poison

### Community 49 - "DataComplexity"
Cohesion: 0.15
Nodes (12): DataComplexity, C1_Low, C2_Mid, C3_High, DataSetGeneratorBase, Shape, DocumentDataSetGenerator, Shape (+4 more)

### Community 50 - "com.unity.ext.nunit"
Cohesion: 0.15
Nodes (13): dependencies, depth, source, version, dependencies, depth, source, url (+5 more)

### Community 51 - "DataScale"
Cohesion: 0.33
Nodes (5): DataScale, S100, S100K, S10K, S1K

### Community 52 - "DocItem_C1"
Cohesion: 0.20
Nodes (10): DocDataSet_C1, items, DocItem_C1, atk, item_id, item_type, name, price (+2 more)

### Community 53 - "com.unity.modules.ai@1.0.0"
Cohesion: 0.18
Nodes (11): dependencies, depth, source, url, version, dependencies, depth, source (+3 more)

### Community 54 - "com.unity.modules.ui@1.0.0"
Cohesion: 0.10
Nodes (21): dependencies, depth, source, version, dependencies, depth, source, version (+13 more)

### Community 55 - "SqlDocCharRow_C3"
Cohesion: 0.40
Nodes (5): SqlDocCharRow_C3, character_id, guild_id, name, user_id

### Community 56 - "com.unity.modules.physics2d"
Cohesion: 0.20
Nodes (10): dependencies, depth, source, version, dependencies, depth, source, version (+2 more)

### Community 59 - "CanonicalDataSet"
Cohesion: 0.27
Nodes (5): V2ArtifactHeader, CanonicalDataSet, Complexity, Master, Runtime

### Community 60 - "HotResult"
Cohesion: 0.07
Nodes (9): HotPathSession, Complexity, Engine, HydrationMs, InTick, PrepareMs, Shape, HotCommand (+1 more)

### Community 61 - "SparseEventLog_C3"
Cohesion: 0.22
Nodes (8): SparseDataSet_C3, events, SparseEventLog_C3, event_id, event_type, payload, timestamp, user_id

### Community 62 - "SqliteRelationC3Row"
Cohesion: 0.22
Nodes (9): SqliteRelationC3Row, account_name, character_id, character_name, effect_type, instance_id, item_id, item_name (+1 more)

### Community 63 - "JObject"
Cohesion: 0.12
Nodes (7): BenchmarkQueryStats, ResearchAPhase7Validation, Options, Measure, Verify, MMeasureGate, ResearchSandboxQueryPresets

### Community 64 - "SqliteDocumentMapper"
Cohesion: 0.14
Nodes (3): SqliteDocumentMapper, AllTables, Field

### Community 65 - "DistributionProfile"
Cohesion: 0.17
Nodes (7): DatasetManifest, V2Artifact, ResearchDataPhase31Validation, OrmHpRow, current_hp, entity_id, Set

### Community 66 - "SqlDocInvRow_C2"
Cohesion: 0.29
Nodes (7): SqlDocInvRow_C2, character_id, instance_id, item_id, item_name, quantity, rarity

### Community 67 - "SqlDocInvRow_C3"
Cohesion: 0.29
Nodes (7): SqlDocInvRow_C3, character_id, durability, instance_id, item_id, item_name, rarity

### Community 68 - "SqlDocItemRow_C1"
Cohesion: 0.29
Nodes (7): SqlDocItemRow_C1, atk, item_id, item_type, name, price, rarity

### Community 69 - "IColdStore"
Cohesion: 0.09
Nodes (5): ColdCommand, ColdLogic, IColdStore, Complexity, InTick

### Community 70 - "MasterDataInput"
Cohesion: 0.13
Nodes (5): CanonicalDataGenerator, SplitMix64, MasterDataInput, HotWorkload, Generator

### Community 71 - "ResearchDataPhase36Validation"
Cohesion: 0.20
Nodes (7): V2RunProgress, V2RunResult, Completed, Summary, ResearchDataPhase36Validation, CountingGenerator, ProgressLog

### Community 72 - "DataComplexity"
Cohesion: 0.22
Nodes (5): DistributionProfile, FixedV1, WeightedV1, ResearchDataPhase32Validation, Set

### Community 73 - "CanonicalDataGenerator.SummarizeDistribution"
Cohesion: 0.80
Nodes (3): DistributionSummary, InventoryBucketCounts, ItemRarityCounts

### Community 75 - "ResearchDataPhase3Validation.RunIntegrity"
Cohesion: 0.14
Nodes (11): CanonicalDataSpec, RuntimeEntityCount, MasterProfile, RuntimeDefaultV1, V2DatasetPlanner, ResearchDataPhase3Validation, Built, OrmEntityRow (+3 more)

### Community 76 - "com.cysharp.unitask"
Cohesion: 0.33
Nodes (6): dependencies, depth, hash, source, version, com.cysharp.unitask

### Community 77 - "com.github-glitchenzo.nugetforunity"
Cohesion: 0.33
Nodes (6): dependencies, depth, hash, source, version, com.github-glitchenzo.nugetforunity

### Community 78 - "com.unity.collab-proxy"
Cohesion: 0.33
Nodes (6): dependencies, depth, source, url, version, com.unity.collab-proxy

### Community 79 - "jillejr.newtonsoft.json-for-unity"
Cohesion: 0.33
Nodes (6): jillejr.newtonsoft.json-for-unity, dependencies, depth, hash, source, version

### Community 81 - "SqlSparseEventRow_C3"
Cohesion: 0.40
Nodes (5): SqlSparseEventRow_C3, event_id, event_type, timestamp, user_id

### Community 82 - "MasterData"
Cohesion: 0.07
Nodes (24): LootTableEntry, ItemId, LootTableId, Weight, MasterData, CharacterDefinitions, EffectDefinitions, ItemDefinitions (+16 more)

### Community 83 - "MasterDataModels.cs"
Cohesion: 0.05
Nodes (43): EffectDefinition, EffectId, EffectType, Value, EffectType, AttackModifier, DefenseModifier, RestoreHp (+35 more)

### Community 84 - "LiteDbSessionBase"
Cohesion: 0.06
Nodes (5): Quests, LiteDbSessionBase, Engine, Shape, IWorldStore

### Community 86 - "RelationalTable"
Cohesion: 0.20
Nodes (6): LiteDbRelationalMapper, AllCollections, Tables, RelationalTable, InsertSql, SelectSql

### Community 87 - "ResearchDataValidation.RunNegative"
Cohesion: 0.17
Nodes (9): ItemTag, ItemId, TagId, ItemTagId, Defensive, Offensive, Recovery, ResearchDataValidation (+1 more)

### Community 89 - "V2BuildStage"
Cohesion: 0.09
Nodes (27): V2DatasetRunner, V2ItemResult, V2ItemStatus, Cancelled, Conflict, Created, Failed, Missing (+19 more)

### Community 90 - "CharacterDefinition"
Cohesion: 0.14
Nodes (14): CharacterDefinition, BaseAttack, BaseDefense, BaseHp, BaseMp, DefinitionId, EntityType, Name (+6 more)

### Community 91 - "Kind"
Cohesion: 0.17
Nodes (12): Kind, Arr, Bool, F64, I32, I64, IdInt, IdText (+4 more)

### Community 92 - "SkillDefinition"
Cohesion: 0.18
Nodes (10): SkillDefinition, Cooldown, MpCost, Name, SkillId, TargetType, TargetType, Area (+2 more)

### Community 93 - "SqliteNativeSession"
Cohesion: 0.11
Nodes (5): NativeStatement, ColumnCount, SqliteNativeSession, ColdPreparedStatementCount, Engine

### Community 94 - "ZoneDefinition"
Cohesion: 0.25
Nodes (8): ZoneDefinition, Name, RecommendedLevel, ZoneId, ZoneType, ZoneType, Field, Town

### Community 95 - "OptimizedCollectionSession"
Cohesion: 0.07
Nodes (3): OptimizedCollectionSession, Engine, Shape

### Community 96 - "Kind"
Cohesion: 0.25
Nodes (8): Kind, Bin8, Bool, F64, I32, I64, Str, StrOrNull

### Community 97 - "ResearchSandboxController"
Cohesion: 0.09
Nodes (8): ResearchSandboxController, IsA, Root, SelectedComplexity, SelectedDistribution, SelectedScale, SelectedShape, Signature

### Community 98 - "SqliteOrmSession"
Cohesion: 0.05
Nodes (35): SqliteOrmSession, DamageDto, Alive, Hp, Engine, HpDto, Hp, IdDto (+27 more)

### Community 99 - "List"
Cohesion: 0.13
Nodes (9): ResearchBPhase5Validation, EngineSpec, Name, MeasuredRun, MixedRun, ProcessMemoryCountersEx, Run, Stat (+1 more)

### Community 100 - "ResearchCPhase6Validation"
Cohesion: 0.13
Nodes (7): ResearchCPhase6Validation, EngineSpec, IsSqlite, Name, Options, Oracle, UncommittedScenario

### Community 101 - "Func"
Cohesion: 0.08
Nodes (12): Change, CollectionHistoryRows, CollectionHistoryStrategy, CommandEntry, Name, Turn, HistoryChanges, HistoryTargets (+4 more)

### Community 102 - "MQuery"
Cohesion: 0.08
Nodes (19): IMasterBackend, ConnectMs, Name, MasterEngines, SqliteNativeBackend, ConnectMs, Name, SqliteOrmBackend (+11 more)

### Community 103 - "com.unity.modules.wind"
Cohesion: 0.40
Nodes (5): dependencies, depth, source, version, com.unity.modules.wind

### Community 104 - "CheckpointHistory"
Cohesion: 0.09
Nodes (20): Checkpoint, CheckpointHistory, All, CanRedo, CanUndo, Count, Current, Cursor (+12 more)

### Community 105 - "QuestProgressState"
Cohesion: 0.50
Nodes (4): QuestProgressState, Completed, InProgress, Rewarded

### Community 107 - "ResearchBPhase4Validation"
Cohesion: 0.12
Nodes (5): ResearchBPhase4Validation, EngineSpec, ExactAlloc, ProcessMemoryCountersEx, Replay

### Community 109 - "MasterAttributeFixture"
Cohesion: 0.12
Nodes (16): AEntry, AType, Boolean, Integer, Null, Real, Text, MasterAttributeFixture (+8 more)

### Community 110 - "ResearchDataPhase37Validation.RunPhase37"
Cohesion: 0.14
Nodes (4): V2Plan, Count, Items, V2PlanGroup

### Community 111 - "ResearchCPhase6Validation.VerifySaveLoad"
Cohesion: 0.19
Nodes (5): GameSave, SaveInput, LoadedSave, PortableState, SaveException

### Community 112 - "MTable"
Cohesion: 0.16
Nodes (8): LiteDbBackend, ConnectMs, Name, MSql, MCol, MTable, Composite, MTables

### Community 113 - "QueryResult"
Cohesion: 0.13
Nodes (9): LiteDbQueryLoader, FormatName, RocksDbQueryLoader, FormatName, QueryResult, ErrorMessage, IsSuccess, Rows (+1 more)

### Community 114 - "TraceCommand"
Cohesion: 0.21
Nodes (7): ColdFixtureKeys, TraceCommand, Name, TraceRunner, CScenarios, CTurn, Probe

### Community 115 - "ValidationRule"
Cohesion: 0.09
Nodes (22): ValidationRule, AliveMismatch, AttributeValue, Complexity, DuplicateEquip, DuplicateKey, EntityTypeMismatch, EquipmentOwner (+14 more)

### Community 116 - "ColdOp"
Cohesion: 0.14
Nodes (14): ColdOp, C01, C02, C03, C04, C05, C06, C07 (+6 more)

### Community 117 - "HistoryStrategy"
Cohesion: 0.16
Nodes (5): ForcedFailureException, TurnOutcome, HistoryStrategy, Name, Session

### Community 118 - "MResult"
Cohesion: 0.22
Nodes (4): MResultAdapter, MResult, MStrict, MStrictRegression

### Community 119 - "MWide"
Cohesion: 0.11
Nodes (17): MWide, I0, I1, I2, I3, I4, I5, I6 (+9 more)

### Community 120 - "SqliteNativeQueryEngine"
Cohesion: 0.18
Nodes (4): SqliteNativeQueryLoader, FormatName, SqliteNativeQueryEngine, FormatName

### Community 121 - "ResearchBPhase5Validation.VerifyContractFixture"
Cohesion: 0.18
Nodes (8): Options, Measure, Verify, MixedProfile, MixedTrace, All, Commands, MixedTraceGenerator

### Community 122 - "HotOp"
Cohesion: 0.16
Nodes (12): HotOp, H01, H02, H03, H04, H05, H06, H07 (+4 more)

### Community 123 - "MKind"
Cohesion: 0.17
Nodes (9): MKind, Aggregate, ItemEffects, ItemFilter, ItemRange, Pk, PriceScalar, QuestChain (+1 more)

### Community 124 - "SqliteSnapshotStrategy"
Cohesion: 0.18
Nodes (4): SqliteSnapshotStrategy, Db, Name, Snap

### Community 125 - "BenchmarkTestManager.ExecuteSessionAndPrintAsync"
Cohesion: 0.18
Nodes (4): QueryExecutionBundle, BenchmarkLogger, LogFilePath, LogFolderPath

### Community 126 - "SqliteChangeLogStrategy"
Cohesion: 0.20
Nodes (3): SqliteChangeLogStrategy, Db, Name

### Community 127 - "MemorySampler"
Cohesion: 0.18
Nodes (3): MemorySampler, Active, ProcessMemoryCountersEx

### Community 128 - "StrategyCatalog.Create"
Cohesion: 0.27
Nodes (3): DeepCopyStrategy, Name, StrategyCatalog

### Community 131 - "MasterQuerySession"
Cohesion: 0.36
Nodes (3): MasterQuerySession, ConnectMs, FormatName

### Community 132 - "MType"
Cohesion: 0.25
Nodes (8): MType, Bool, Int32, Int64, Null, Real, Text, Variant

### Community 135 - "AttributeValueType"
Cohesion: 0.40
Nodes (5): AttributeValueType, Boolean, Integer, Real, Text

### Community 137 - "PartyRole"
Cohesion: 0.67
Nodes (3): PartyRole, Leader, Member

### Community 138 - "RelationType"
Cohesion: 0.67
Nodes (3): RelationType, Ally, Enemy

### Community 139 - "SlotType"
Cohesion: 0.67
Nodes (3): SlotType, Body, MainHand

## Knowledge Gaps
- **905 isolated node(s):** `IsOpen`, `LastError`, `AllocatedBytesPerOp`, `AllocationMeasurementNote`, `AllocationMeasurementSupported` (+900 more)
  These have ≤1 connection - possible missing edges. (Counts symbols only; 1244 node(s) total have ≤1 connection when file, concept and rationale nodes are included.)
- **17 thin communities (<3 nodes) omitted from report** — run `graphify query` to explore isolated nodes.

## Suggested Questions
_Questions this graph is uniquely positioned to answer:_

- **Why does `SqliteFormatBuilder` connect `SqliteFormatBuilder` to `SqlDocInvRow_C2`, `SqlDocInvRow_C3`, `SqlDocItemRow_C1`, `RocksDbFormatBuilder`, `system`, `SqlSparseEventRow_C3`, `SqlDocCharRow_C3`, `FormatBuilderBase`?**
  _High betweenness centrality (0.043) - this node is a cross-community bridge._
- **Are the 19 inferred relationships involving `HotResult` (e.g. with `ResearchBPhase4Validation.CheckCooldown()` and `ResearchBPhase4Validation.Execute()`) actually correct?**
  _`HotResult` has 19 INFERRED edges - model-reasoned connections that need verification._
- **What connects `IsOpen`, `LastError`, `AllocatedBytesPerOp` to the rest of the system?**
  _905 weakly-connected nodes found - possible missing edges._
- **Should `BenchmarkQueryLogEntry` be split into smaller, more focused modules?**
  _Cohesion score 0.034482758620689655 - nodes in this community are weakly interconnected._
- **Why does `FormatBuilderBase` connect `FormatBuilderBase` to `BenchmarkDataGenerator`, `Dictionary`, `RocksDbFormatBuilder`, `LiteDbFormatBuilder`, `SqliteFormatBuilder`, `system`, `DataComplexity`, `DataShape`, `CanonicalDataSet`?**
  _High betweenness centrality (0.041) - this node is a cross-community bridge._
- **Are the 19 inferred relationships involving `CanonicalDataSet` (e.g. with `CanonicalDataGenerator.Build()` and `DocumentMapper.FromDocuments()`) actually correct?**
  _`CanonicalDataSet` has 19 INFERRED edges - model-reasoned connections that need verification._
- **Should `IDataLoader` be split into smaller, more focused modules?**
  _Cohesion score 0.07716701902748414 - nodes in this community are weakly interconnected._