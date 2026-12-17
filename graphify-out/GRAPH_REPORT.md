# Graph Report - SQLiteMemoryEngine  (2026-12-18)

## Corpus Check
- cluster-only mode — file stats not available

## Summary
- 2577 nodes · 7108 edges · 107 communities (92 shown, 15 thin omitted)
- Extraction: 90% EXTRACTED · 10% INFERRED · 0% AMBIGUOUS · INFERRED: 741 edges (avg confidence: 0.84)
- Token cost: 0 input · 0 output

## Graph Freshness
- Built from commit: `c36aa17d`
- Run `git rev-parse HEAD` and compare to check if the graph is stale.
- Run `graphify update .` after code changes (no API cost).

## Community Hubs (Navigation)
- SqliteNativeConnection
- BenchmarkQueryLogEntry
- RawBinaryQueryEngine
- IDataLoader
- QuerySpec
- DBGenerator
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
- BenchmarkDataSpec
- RocksDbQueryEngine
- ResearchDataPhase33Validation
- Ctx
- V2DatasetBuilder.VerifyPublished
- RelationalBulkLoadModule.RelationalBulkLoadModule
- com.unity.render-pipelines.core
- DataShape
- List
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
- TargetFormat
- DocumentMapper.FromDocuments
- RocksDbFormatBuilder
- com.unity.modules.physics@1.0.0
- com.unity.modules.imageconversion
- BenchmarkProgressStage
- LiteDbFormatBuilder
- SqliteFormatBuilder
- SqliteV2FormatBuilder
- ResearchDataPhase35Validation
- MasterDataModels.cs
- DataSetGeneratorBase
- com.unity.ext.nunit
- DataComplexity
- DocItem_C1
- com.unity.modules.ai@1.0.0
- com.unity.modules.ui@1.0.0
- SqlDocCharRow_C3
- com.unity.modules.physics2d
- ResearchDataPhase34Validation
- CanonicalHashWriter
- CanonicalDataSet
- SparseEntity_C2
- SparseEventLog_C3
- SqliteRelationC3Row
- SparseItem_C1
- SqliteDocumentMapper
- DistributionProfile
- SqlDocInvRow_C2
- SqlDocInvRow_C3
- SqlDocItemRow_C1
- SqliteDocItemC1Row
- EntityAttribute
- ResearchDataPhase36Validation
- DataComplexity
- CanonicalDataSpec
- DocumentUnwindHelper.Unwind
- ResearchDataPhase3Validation.RunIntegrity
- com.cysharp.unitask
- com.github-glitchenzo.nugetforunity
- com.unity.collab-proxy
- jillejr.newtonsoft.json-for-unity
- RelationalMapper.FromRows
- SqlSparseEventRow_C3
- MasterData
- ItemDefinition
- V2DatasetRunner.Run
- BsonDocument
- RelationalTable
- ResearchDataValidation.RunNegative
- ResearchDataPhase2Validation
- V2BuildStage
- CharacterDefinition
- Kind
- SkillDefinition
- QuestDefinition
- ZoneDefinition
- BenchmarkGenerationRequest
- Kind
- TargetComplexity
- TargetScale
- TargetShape
- Shapes
- FlatBuffersCompilerWindow
- Formats
- com.unity.modules.wind
- SqlDocUserRow_C3
- QuestProgressState

## God Nodes (most connected - your core abstractions)
1. `QuerySpec` - 79 edges
2. `ResearchDataPhase37Validation` - 65 edges
3. `CanonicalDataSet` - 65 edges
4. `QueryResult` - 64 edges
5. `BenchmarkQueryLogEntry` - 61 edges
6. `SqliteNativeConnection` - 54 edges
7. `DistributionProfile` - 54 edges
8. `V2StorageFormat` - 44 edges
9. `ResearchDataPhase35Validation` - 39 edges
10. `Ctx` - 37 edges

## Surprising Connections (you probably didn't know these)
- `SqliteNativeQueryEngine` --references--> `SqlCompilation`  [EXTRACTED]
  Assets/01.Scripts/Query/QueryEngines/SqliteNativeQueryEngine.cs → Assets/01.Scripts/Query/QuerySpec.cs
- `SqliteNativeLoader` --references--> `SqliteNativeConnection`  [EXTRACTED]
  Assets/01.Scripts/Bulk Loading/DataLoaders.cs → Assets/01.Scripts/Util/SqliteNativeConnection.cs
- `ActiveRun` --references--> `V2Plan`  [EXTRACTED]
  Assets/01.Scripts/Builder/Editor/V2DBGenerator.cs → Assets/01.Scripts/Builder/Editor/V2DatasetRunner.cs
- `V2PlanGroup` --references--> `CanonicalDataSpec`  [EXTRACTED]
  Assets/01.Scripts/Builder/Editor/V2DatasetRunner.cs → Assets/01.Scripts/Builder/CanonicalDataSpec.cs
- `V2PlanItem` --references--> `CanonicalDataSpec`  [EXTRACTED]
  Assets/01.Scripts/Builder/Editor/V2DatasetRunner.cs → Assets/01.Scripts/Builder/CanonicalDataSpec.cs

## Import Cycles
- None detected.

## Communities (107 total, 15 thin omitted)

### Community 0 - "SqliteNativeConnection"
Cohesion: 0.10
Nodes (5): SqliteNativeQueryEngine, FormatName, SqliteNativeConnection, IsOpen, LastError

### Community 1 - "BenchmarkQueryLogEntry"
Cohesion: 0.03
Nodes (58): BenchmarkQueryLogEntry, AllocatedBytesPerOp, AllocationMeasurementNote, AllocationMeasurementSupported, AverageMs, BaselineEngine, Complexity, ComplexityLevel (+50 more)

### Community 2 - "RawBinaryQueryEngine"
Cohesion: 0.16
Nodes (5): RawBinaryQueryEngine, BinaryCursor, Position, FormatName, TableIndex

### Community 3 - "IDataLoader"
Cohesion: 0.06
Nodes (24): BenchmarkQueryStats, BenchmarkRunner, IDataLoader, FormatName, FlatBuffersLoader, FormatName, FlatBuffersQueryLoader, FormatName (+16 more)

### Community 4 - "QuerySpec"
Cohesion: 0.06
Nodes (35): LiteDbQueryLoader, FormatName, RocksDbQueryLoader, FormatName, SqliteNativeQueryLoader, FormatName, SqliteOrmQueryLoader, FormatName (+27 more)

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

### Community 13 - "com.unity.modules.unitywebrequest@1.0.0"
Cohesion: 0.09
Nodes (25): dependencies, depth, source, version, dependencies, depth, source, version (+17 more)

### Community 14 - "DocInventoryItem_C3"
Cohesion: 0.10
Nodes (23): DocCharacter_C3, character_id, guild_id, inventories, name, DocDataSet_C3, users, DocEffect_C3 (+15 more)

### Community 15 - "dependencies"
Cohesion: 0.04
Nodes (93): dependencies, com.cysharp.unitask@https://github.com/Cysharp/UniTask.gi..., com.github-glitchenzo.nugetforunity@https://github.com/GlitchEnzo/NuGetFo..., com.unity.ai.navigation@2.0.12, com.unity.collab-proxy@2.12.4, com.unity.ide.rider@3.0.39, com.unity.ide.visualstudio@2.0.26, com.unity.inputsystem@1.19.0 (+85 more)

### Community 16 - "system"
Cohesion: 0.05
Nodes (38): SqliteDocRelationC1Row, item_id, name, tag_name, SqliteDocRelationC2Row, character_id, instance_id, item_name (+30 more)

### Community 17 - "ResearchDataPhase37Validation"
Cohesion: 0.08
Nodes (18): V2Plan, Count, Items, V2PlanGroup, V2PlanItem, Label, ResearchDataPhase37Validation, BatchCancellation (+10 more)

### Community 18 - "com.unity.modules.audio@1.0.0"
Cohesion: 0.08
Nodes (28): com.unity.modules.animation@1.0.0, com.unity.modules.animation, dependencies, depth, source, version, dependencies, depth (+20 more)

### Community 19 - "BenchmarkDataSpec"
Cohesion: 0.12
Nodes (12): BenchmarkDataSpec, BaseFileName, Complexity, ComplexityStr, Count, MaxChildrenPerEntity, MinChildrenPerEntity, Scale (+4 more)

### Community 20 - "RocksDbQueryEngine"
Cohesion: 0.15
Nodes (5): RocksDbQueryEngine, FormatName, TableDescriptor, BinaryDecoder, KeyPrefix

### Community 21 - "ResearchDataPhase33Validation"
Cohesion: 0.09
Nodes (18): LiteDbSparseMapper, AllCollections, SparseAttributeValue, Value, ValueType, SparseDataSet, AttributeCount, SparseMapper (+10 more)

### Community 22 - "Ctx"
Cohesion: 0.08
Nodes (29): CanonicalStateValidator, Ctx, ValidationIssue, Key, Kind, Message, Rule, ValidationRule (+21 more)

### Community 23 - "V2DatasetBuilder.VerifyPublished"
Cohesion: 0.11
Nodes (22): LiteDbRelationalV2FormatBuilder, Format, Shape, LiteDbV2FormatBuilder, Format, Shape, SqliteDocumentV2FormatBuilder, Format (+14 more)

### Community 24 - "RelationalBulkLoadModule.RelationalBulkLoadModule"
Cohesion: 0.10
Nodes (28): SqliteNativeLoader, FormatName, RelDataSet_C3, RelItemEffectLink_C3, effect_id, item_id, RelMasterEffect_C3, effect_id (+20 more)

### Community 25 - "com.unity.render-pipelines.core"
Cohesion: 0.07
Nodes (29): depth, source, version, dependencies, depth, source, version, dependencies (+21 more)

### Community 26 - "DataShape"
Cohesion: 0.09
Nodes (26): DataShape, Document, Relational, Sparse, BenchmarkResult, CustomData, BulkLoadContext, BaseFileName (+18 more)

### Community 27 - "List"
Cohesion: 0.14
Nodes (13): QueryComparison, Equal, GreaterThan, GreaterThanOrEqual, LessThan, LessThanOrEqual, NotEqual, QueryPredicate (+5 more)

### Community 28 - "com.unity.modules.androidjni"
Cohesion: 0.40
Nodes (5): dependencies, depth, source, version, com.unity.modules.androidjni

### Community 29 - "FormatBuilderBase"
Cohesion: 0.08
Nodes (13): FormatBuilderBase, FormatName, IsLegacyFormat, FlatBuffersFormatBuilder, FormatName, JsonFormatBuilder, FormatName, IsLegacyFormat (+5 more)

### Community 30 - "SqliteORMQueryEngine.SqliteORMQueryEngine"
Cohesion: 0.09
Nodes (22): SqliteDocCharC2Row, character_id, cur_hp, level, name, SqliteDocUserC3Row, account_name, created_at (+14 more)

### Community 31 - "V2DBGenerator"
Cohesion: 0.12
Nodes (14): V2RunProgress, V2DBGenerator, ActiveRun, Distributions, All, FixedV1, None, WeightedV1 (+6 more)

### Community 32 - "com.unity.mathematics@1.2.1"
Cohesion: 0.05
Nodes (39): dependencies, depth, source, url, version, dependencies, dependencies, depth (+31 more)

### Community 33 - "BenchmarkDataGenerator"
Cohesion: 0.19
Nodes (6): BenchmarkDataGenerator, IDataFormatBuilder, FormatName, IsLegacyFormat, IDataSetGenerator, Shape

### Community 34 - "BenchmarkTestManager"
Cohesion: 0.10
Nodes (11): BenchmarkProgress, ThreadSafeBenchmarkProgress, EngineCount, EngineIndex, EngineName, BenchmarkTestManager, QueryExecutionBundle, VerificationState (+3 more)

### Community 35 - "RelMasterItem_C2"
Cohesion: 0.10
Nodes (24): RelDataSet_C2, RelItemTag_C2, item_id, tag_name, RelMasterItem_C2, base_atk, item_code, item_id (+16 more)

### Community 36 - "DocCharacter_C2"
Cohesion: 0.14
Nodes (15): DocCharacter_C2, character_id, cur_hp, inventories, level, name, DocDataSet_C2, characters (+7 more)

### Community 37 - "RelMasterItem_C1"
Cohesion: 0.12
Nodes (17): RelationalDataSetGenerator, Shape, RelDataSet_C1, RelMasterItem_C1, atk, item_id, item_type, name (+9 more)

### Community 38 - "TargetFormat"
Cohesion: 0.14
Nodes (11): TargetFormat, All, FlatBuffers, JSON, LiteDB, MessagePack, None, RawBinary (+3 more)

### Community 39 - "DocumentMapper.FromDocuments"
Cohesion: 0.16
Nodes (21): EntityRelation, EntityState, EquipmentState, InventoryEntry, PartyMember, PartyRole, Leader, Member (+13 more)

### Community 41 - "com.unity.modules.physics@1.0.0"
Cohesion: 0.06
Nodes (32): depth, source, url, version, dependencies, depth, source, version (+24 more)

### Community 42 - "com.unity.modules.imageconversion"
Cohesion: 0.13
Nodes (15): dependencies, depth, source, version, dependencies, depth, source, version (+7 more)

### Community 43 - "BenchmarkProgressStage"
Cohesion: 0.22
Nodes (9): BenchmarkProgressStage, Canceled, Completed, Failed, Finalizing, Measurement, Preparing, Verification (+1 more)

### Community 45 - "SqliteFormatBuilder"
Cohesion: 0.06
Nodes (38): SqliteFormatBuilder, FormatName, SqlDocCharRow_C2, character_id, cur_hp, level, name, SqlDocEffRow_C3 (+30 more)

### Community 46 - "SqliteV2FormatBuilder"
Cohesion: 0.12
Nodes (8): LogicalRecordCounts, SqliteSparseV2FormatBuilder, Format, Shape, SqliteV2FormatBuilder, Format, Shape, V2ReadBack

### Community 47 - "ResearchDataPhase35Validation"
Cohesion: 0.18
Nodes (5): LiteDbSparseV2FormatBuilder, Format, Shape, ResearchDataPhase35Validation, Set

### Community 48 - "MasterDataModels.cs"
Cohesion: 0.09
Nodes (27): EffectDefinition, EffectId, EffectType, Value, EffectType, AttackModifier, DefenseModifier, RestoreHp (+19 more)

### Community 49 - "DataSetGeneratorBase"
Cohesion: 0.28
Nodes (6): DataSetGeneratorBase, Shape, DocumentDataSetGenerator, Shape, SparseDataSetGenerator, Shape

### Community 50 - "com.unity.ext.nunit"
Cohesion: 0.15
Nodes (13): dependencies, depth, source, version, dependencies, depth, source, url (+5 more)

### Community 51 - "DataComplexity"
Cohesion: 0.17
Nodes (9): DataComplexity, C1_Low, C2_Mid, C3_High, DataScale, S100, S100K, S10K (+1 more)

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
Cohesion: 0.20
Nodes (6): V2ArtifactHeader, CanonicalDataSet, Complexity, Master, Runtime, CanonicalStateHash

### Community 60 - "SparseEntity_C2"
Cohesion: 0.25
Nodes (8): SparseDataSet_C2, entities, SparseEntity_C2, category, entity_id, metadata, name, stats

### Community 61 - "SparseEventLog_C3"
Cohesion: 0.25
Nodes (8): SparseDataSet_C3, events, SparseEventLog_C3, event_id, event_type, payload, timestamp, user_id

### Community 62 - "SqliteRelationC3Row"
Cohesion: 0.22
Nodes (9): SqliteRelationC3Row, account_name, character_id, character_name, effect_type, instance_id, item_id, item_name (+1 more)

### Community 63 - "SparseItem_C1"
Cohesion: 0.29
Nodes (7): SparseDataSet_C1, items, SparseItem_C1, attributes, item_id, item_type, name

### Community 64 - "SqliteDocumentMapper"
Cohesion: 0.14
Nodes (3): SqliteDocumentMapper, AllTables, Field

### Community 65 - "DistributionProfile"
Cohesion: 0.17
Nodes (8): DistributionProfile, FixedV1, WeightedV1, ResearchDataPhase31Validation, OrmHpRow, current_hp, entity_id, Set

### Community 66 - "SqlDocInvRow_C2"
Cohesion: 0.29
Nodes (7): SqlDocInvRow_C2, character_id, instance_id, item_id, item_name, quantity, rarity

### Community 67 - "SqlDocInvRow_C3"
Cohesion: 0.29
Nodes (7): SqlDocInvRow_C3, character_id, durability, instance_id, item_id, item_name, rarity

### Community 68 - "SqlDocItemRow_C1"
Cohesion: 0.29
Nodes (7): SqlDocItemRow_C1, atk, item_id, item_type, name, price, rarity

### Community 69 - "SqliteDocItemC1Row"
Cohesion: 0.29
Nodes (7): SqliteDocItemC1Row, atk, item_id, item_type, name, price, rarity

### Community 70 - "EntityAttribute"
Cohesion: 0.17
Nodes (8): CanonicalDataGenerator, SplitMix64, AttributeValueType, Boolean, Integer, Real, Text, EntityAttribute

### Community 71 - "ResearchDataPhase36Validation"
Cohesion: 0.29
Nodes (3): ResearchDataPhase36Validation, CountingGenerator, ProgressLog

### Community 73 - "CanonicalDataSpec"
Cohesion: 0.15
Nodes (13): CanonicalGenerationResult, DataSet, Manifest, CanonicalDataSpec, RuntimeEntityCount, MasterProfile, RuntimeDefaultV1, DatasetManifest (+5 more)

### Community 75 - "ResearchDataPhase3Validation.RunIntegrity"
Cohesion: 0.26
Nodes (6): ResearchDataPhase3Validation, Built, OrmEntityRow, current_hp, entity_id, max_hp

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

### Community 80 - "RelationalMapper.FromRows"
Cohesion: 0.17
Nodes (9): LootTableEntry, ItemId, LootTableId, Weight, SkillEffectLink, EffectId, SkillId, RelationalMapper (+1 more)

### Community 81 - "SqlSparseEventRow_C3"
Cohesion: 0.40
Nodes (5): SqlSparseEventRow_C3, event_id, event_type, timestamp, user_id

### Community 82 - "MasterData"
Cohesion: 0.10
Nodes (18): MasterData, CharacterDefinitions, EffectDefinitions, ItemDefinitions, ItemEffectLinks, ItemTags, LootTableEntries, QuestDefinitions (+10 more)

### Community 83 - "ItemDefinition"
Cohesion: 0.10
Nodes (20): ItemDefinition, BaseAttack, BaseDefense, ItemId, ItemType, Name, Price, Rarity (+12 more)

### Community 84 - "V2DatasetRunner.Run"
Cohesion: 0.18
Nodes (14): V2DatasetRunner, V2ItemResult, V2ItemStatus, Cancelled, Conflict, Created, Failed, Missing (+6 more)

### Community 86 - "RelationalTable"
Cohesion: 0.20
Nodes (6): LiteDbRelationalMapper, AllCollections, Tables, RelationalTable, InsertSql, SelectSql

### Community 89 - "V2BuildStage"
Cohesion: 0.12
Nodes (16): V2BuildStage, Cancelled, Conflict, Counts, Files, Hash, Header, Input (+8 more)

### Community 90 - "CharacterDefinition"
Cohesion: 0.13
Nodes (14): CharacterDefinition, BaseAttack, BaseDefense, BaseHp, BaseMp, DefinitionId, EntityType, Name (+6 more)

### Community 91 - "Kind"
Cohesion: 0.17
Nodes (12): Kind, Arr, Bool, F64, I32, I64, IdInt, IdText (+4 more)

### Community 92 - "SkillDefinition"
Cohesion: 0.18
Nodes (10): SkillDefinition, Cooldown, MpCost, Name, SkillId, TargetType, TargetType, Area (+2 more)

### Community 93 - "QuestDefinition"
Cohesion: 0.22
Nodes (8): QuestDefinition, Name, QuestId, QuestType, RequiredProgress, QuestType, Collect, Hunt

### Community 94 - "ZoneDefinition"
Cohesion: 0.22
Nodes (8): ZoneDefinition, Name, RecommendedLevel, ZoneId, ZoneType, ZoneType, Field, Town

### Community 95 - "BenchmarkGenerationRequest"
Cohesion: 0.25
Nodes (8): BenchmarkGenerationRequest, Complexities, Formats, MaxChildrenPerEntity, MinChildrenPerEntity, Scales, Seed, Shapes

### Community 96 - "Kind"
Cohesion: 0.25
Nodes (8): Kind, Bin8, Bool, F64, I32, I64, Str, StrOrNull

### Community 97 - "TargetComplexity"
Cohesion: 0.29
Nodes (6): TargetComplexity, All, C1_Low, C2_Mid, C3_High, None

### Community 98 - "TargetScale"
Cohesion: 0.29
Nodes (7): TargetScale, All, None, S100, S100K, S10K, S1K

### Community 99 - "TargetShape"
Cohesion: 0.33
Nodes (6): TargetShape, All, Document, None, Relational, Sparse

### Community 100 - "Shapes"
Cohesion: 0.33
Nodes (6): Shapes, All, Document, None, Relational, Sparse

### Community 102 - "Formats"
Cohesion: 0.40
Nodes (5): Formats, All, LiteDB, None, SQLite

### Community 103 - "com.unity.modules.wind"
Cohesion: 0.40
Nodes (5): dependencies, depth, source, version, com.unity.modules.wind

### Community 104 - "SqlDocUserRow_C3"
Cohesion: 0.50
Nodes (4): SqlDocUserRow_C3, account_name, created_at, user_id

### Community 105 - "QuestProgressState"
Cohesion: 0.50
Nodes (4): QuestProgressState, Completed, InProgress, Rewarded

## Knowledge Gaps
- **722 isolated node(s):** `FormatName`, `IsOpen`, `LastError`, `AllocatedBytesPerOp`, `AllocationMeasurementNote` (+717 more)
  These have ≤1 connection - possible missing edges. (Counts symbols only; 1024 node(s) total have ≤1 connection when file, concept and rationale nodes are included.)
- **15 thin communities (<3 nodes) omitted from report** — run `graphify query` to explore isolated nodes.

## Suggested Questions
_Questions this graph is uniquely positioned to answer:_

- **Why does `FormatBuilderBase` connect `FormatBuilderBase` to `BenchmarkDataGenerator`, `Dictionary`, `RocksDbFormatBuilder`, `LiteDbFormatBuilder`, `SqliteFormatBuilder`, `system`, `DataComplexity`, `BenchmarkDataSpec`, `DataShape`, `CanonicalDataSet`?**
  _High betweenness centrality (0.047) - this node is a cross-community bridge._
- **Are the 8 inferred relationships involving `CanonicalDataSet` (e.g. with `CanonicalDataGenerator.Build()` and `DocumentMapper.FromDocuments()`) actually correct?**
  _`CanonicalDataSet` has 8 INFERRED edges - model-reasoned connections that need verification._
- **What connects `FormatName`, `IsOpen`, `LastError` to the rest of the system?**
  _722 weakly-connected nodes found - possible missing edges._
- **Should `SqliteNativeConnection` be split into smaller, more focused modules?**
  _Cohesion score 0.10491803278688525 - nodes in this community are weakly interconnected._
- **Why does `SqliteFormatBuilder` connect `SqliteFormatBuilder` to `SqlDocInvRow_C2`, `SqlDocInvRow_C3`, `SqlDocItemRow_C1`, `SqlDocUserRow_C3`, `LiteDbFormatBuilder`, `system`, `SqlSparseEventRow_C3`, `SqlDocCharRow_C3`, `FormatBuilderBase`?**
  _High betweenness centrality (0.043) - this node is a cross-community bridge._
- **Should `BenchmarkQueryLogEntry` be split into smaller, more focused modules?**
  _Cohesion score 0.034482758620689655 - nodes in this community are weakly interconnected._
- **Why does `QuerySpec` connect `QuerySpec` to `SqliteNativeConnection`, `RawBinaryQueryEngine`, `BenchmarkTestManager`, `IDataLoader`, `Dictionary`, `QuerySpecParser.Parse`, `LiteDbQueryEngine`, `system`, `RocksDbQueryEngine`, `List`?**
  _High betweenness centrality (0.039) - this node is a cross-community bridge._