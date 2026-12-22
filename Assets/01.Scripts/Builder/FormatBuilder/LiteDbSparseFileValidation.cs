using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace SQLiteMemoryEngine.ResearchData.Storage
{
    /// <summary>체크포인트된 LiteDB 5.0.20 v8 파일의 BSON 키를 BsonDocument 역직렬화 전에 검사한다.</summary>
    internal static class LiteDbSparseFileValidation
    {
        // LiteDB v8 BasePage, HeaderPage, DataBlock 및 고정 슬롯 푸터의 디스크 레이아웃.
        const int PageSize = 8192;
        const int PageHeaderSize = 32;
        const int PageTypeOffset = 4;
        const int CollectionOffset = 19;
        const int HighestSlotOffset = 30;
        const int SlotSize = 4;
        const int BlockHeaderSize = 6;
        const int FileVersionOffset = 59;
        const int MaxDocumentSize = 16683050;
        const byte HeaderPage = 1, DataPage = 4;
        static readonly byte[] Header = Encoding.ASCII.GetBytes("** This is a LiteDB file **");
        static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        internal static void CheckBsonKeys(Stream file)
        {
            long pages = file.Length / PageSize;
            if (pages == 0 || pages > uint.MaxValue || file.Length % PageSize != 0)
                throw new FormatException("LiteDB 페이지 크기 불일치");

            var page = new byte[PageSize];
            var continuation = new byte[PageSize];
            ReadPage(file, 0, page);
            if (page[PageTypeOffset] != HeaderPage || page[FileVersionOffset] != 8 ||
                !page.AsSpan(PageHeaderSize, Header.Length).SequenceEqual(Header))
                throw new FormatException("LiteDB Sparse는 LiteDB v8 평문 파일이 필요함");

            var fieldSets = new List<HashSet<string>>();
            var linkedBlocks = new HashSet<(uint Page, int Slot)>();
            int continuationCount = 0;
            for (uint pageId = 1; pageId < pages; pageId++)
            {
                ReadPage(file, pageId, page);
                int highest = page[HighestSlotOffset];
                if (page[PageTypeOffset] != DataPage || highest == byte.MaxValue) continue;
                for (int slot = 0; slot <= highest; slot++)
                {
                    try
                    {
                        var block = Block(page, slot);
                        if (block.IsEmpty) continue;
                        if (block[0] == 1) { continuationCount++; continue; } // 이어지는 블록은 시작 슬롯에서 검사한다.
                        if (block[0] != 0) throw new FormatException("데이터 블록의 연속 여부 표시 오류");
                        if (NoNextBlock(block))
                            CheckDocument(block.Slice(BlockHeaderSize), fieldSets, 0);
                        else
                            CheckDocument(ReadChain(file, pages, CollectionId(page), block, continuation, linkedBlocks), fieldSets, 0);
                    }
                    catch (FormatException ex)
                    {
                        throw new FormatException($"LiteDB BSON 페이지 {pageId}, 슬롯 {slot}: {ex.Message}", ex);
                    }
                }
            }
            if (linkedBlocks.Count != continuationCount) throw new FormatException("시작 블록에 연결되지 않은 BSON 연속 블록");
        }

        static void ReadPage(Stream file, uint pageId, byte[] page)
        {
            file.Position = (long)pageId * PageSize;
            for (int read = 0; read < PageSize;)
            {
                int count = file.Read(page, read, PageSize - read);
                if (count == 0) throw new FormatException($"LiteDB 페이지 {pageId}가 잘림");
                read += count;
            }
        }

        static ReadOnlySpan<byte> Block(byte[] page, int slot)
        {
            int highest = page[HighestSlotOffset];
            if (highest == byte.MaxValue || slot > highest) throw new FormatException("데이터 블록 슬롯 범위 오류");
            int footer = PageSize - (slot + 1) * SlotSize;
            int length = BinaryPrimitives.ReadUInt16LittleEndian(page.AsSpan(footer));
            int position = BinaryPrimitives.ReadUInt16LittleEndian(page.AsSpan(footer + 2));
            if (position == 0 && length == 0) return default;
            if (position < PageHeaderSize || length <= BlockHeaderSize || position + length > PageSize - (highest + 1) * SlotSize)
                throw new FormatException("데이터 블록 범위 오류");
            return page.AsSpan(position, length);
        }

        static uint CollectionId(byte[] page) => BinaryPrimitives.ReadUInt32LittleEndian(page.AsSpan(CollectionOffset));

        static bool NoNextBlock(ReadOnlySpan<byte> block) =>
            BinaryPrimitives.ReadUInt32LittleEndian(block.Slice(1)) == uint.MaxValue && block[5] == byte.MaxValue;

        static byte[] ReadChain(Stream file, long pages, uint collection, ReadOnlySpan<byte> block,
            byte[] continuation, HashSet<(uint Page, int Slot)> linkedBlocks)
        {
            int size = BsonLength(block.Slice(BlockHeaderSize));
            var document = new byte[size];
            int used = 0;
            while (true)
            {
                var payload = block.Slice(BlockHeaderSize);
                if (payload.Length > size - used) throw new FormatException("BSON 블록 체인이 선언 길이를 초과함");
                payload.CopyTo(document.AsSpan(used));
                used += payload.Length;
                if (NoNextBlock(block)) break;

                uint nextPage = BinaryPrimitives.ReadUInt32LittleEndian(block.Slice(1));
                int nextSlot = block[5];
                if (used == size || nextPage == 0 || nextPage >= pages) throw new FormatException("BSON 블록 체인 주소 오류");
                if (!linkedBlocks.Add((nextPage, nextSlot))) throw new FormatException("BSON 연속 블록 주소 중복");
                ReadPage(file, nextPage, continuation);
                if (continuation[PageTypeOffset] != DataPage || CollectionId(continuation) != collection)
                    throw new FormatException("BSON 블록 체인의 컬렉션 불일치");
                block = Block(continuation, nextSlot);
                if (block.IsEmpty || block[0] != 1) throw new FormatException("BSON 블록 체인의 연속 블록이 아님");
            }
            if (used != size) throw new FormatException("BSON 블록 체인이 선언 길이보다 짧음");
            return document;
        }

        static int BsonLength(ReadOnlySpan<byte> bytes)
        {
            if (bytes.Length < 4) throw new FormatException("BSON 길이 필드 누락");
            int length = BinaryPrimitives.ReadInt32LittleEndian(bytes);
            if (length < 5 || length > MaxDocumentSize) throw new FormatException("BSON 문서 길이 범위 오류");
            return length;
        }

        static void CheckDocument(ReadOnlySpan<byte> document, List<HashSet<string>> fieldSets, int depth)
        {
            // V2 Sparse의 BSON은 Entity 속성 Document 한 단계만 사용한다.
            if (depth > 32) throw new FormatException("BSON 중첩 깊이 초과");
            if (BsonLength(document) != document.Length || document[document.Length - 1] != 0)
                throw new FormatException("BSON 문서 길이 또는 종료 바이트 불일치");

            if (depth == fieldSets.Count) fieldSets.Add(new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            var names = fieldSets[depth];
            names.Clear();
            var remaining = document.Slice(4, document.Length - 5);
            while (!remaining.IsEmpty)
            {
                byte type = remaining[0];
                remaining = remaining.Slice(1);
                int nameLength = remaining.IndexOf((byte)0);
                if (nameLength < 0) throw new FormatException("BSON 필드명 종료 바이트 누락");
                string name;
                try { name = StrictUtf8.GetString(remaining.Slice(0, nameLength)); }
                catch (DecoderFallbackException ex) { throw new FormatException("BSON 필드명 UTF-8 오류", ex); }
                if (!names.Add(name)) throw new FormatException($"중복 BSON 필드 '{name}'");

                remaining = remaining.Slice(nameLength + 1);
                int width = ValueWidth(type, remaining);
                if (width > remaining.Length) throw new FormatException($"BSON 필드 '{name}' 값이 잘림");
                if (type == 0x03 || type == 0x04) CheckDocument(remaining.Slice(0, width), fieldSets, depth + 1);
                remaining = remaining.Slice(width);
            }
        }

        static int ValueWidth(byte type, ReadOnlySpan<byte> value)
        {
            switch (type)
            {
                case 0x01: case 0x09: case 0x12: return 8; // Double, DateTime, Int64
                case 0x02: return SizedValueWidth(value, 4, 1); // String
                case 0x03: case 0x04: return BsonLength(value); // Document, Array
                case 0x05: return SizedValueWidth(value, 5, 0); // Binary (길이 + subtype)
                case 0x07: return 12; // ObjectId
                case 0x08: return 1; // Boolean
                case 0x10: return 4; // Int32
                case 0x13: return 16; // Decimal
                case 0x0a: case 0x7f: case 0xff: return 0; // Null, MaxValue, MinValue
                default: throw new FormatException($"지원하지 않는 BSON 값 타입 0x{type:X2}");
            }
        }

        static int SizedValueWidth(ReadOnlySpan<byte> value, int prefix, int minimum)
        {
            if (value.Length < prefix) throw new FormatException("BSON 값 길이 필드 누락");
            int length = BinaryPrimitives.ReadInt32LittleEndian(value);
            if (length < minimum || length > value.Length - prefix) throw new FormatException("BSON 값 길이 범위 오류");
            return prefix + length;
        }
    }
}
