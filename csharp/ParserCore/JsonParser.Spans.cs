using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ParserCore;

// Maps extracted values back to UTF-16 offsets in the original input for highlighting.
public sealed partial class JsonParserEvaluator
{
    private static Dictionary<string, (int Index, int Length)> IndexValueSpans(string input, CancellationToken cancellation)
    {
        var result = new Dictionary<string, (int Index, int Length)>(StringComparer.Ordinal);
        byte[] utf8 = Encoding.UTF8.GetBytes(input);
        int[] byteToChar = BuildByteToCharMap(input, utf8.Length);
        var reader = new Utf8JsonReader(utf8, new JsonReaderOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip,
            MaxDepth = 64
        });
        var containers = new Stack<(bool IsArray, int ArrayIndex, string Path, int StartChar)>();
        string? pendingProperty = null;
        int tokensRead = 0;

        string CurrentPath()
        {
            if (containers.Count == 0)
                return "/";
            var top = containers.Peek();
            string basePath = top.Path == "/" ? "" : top.Path;
            if (top.IsArray)
                return basePath + "/" + top.ArrayIndex;
            return pendingProperty is null ? top.Path : basePath + "/" + pendingProperty;
        }

        void AdvanceParentArray()
        {
            if (containers.Count > 0 && containers.Peek().IsArray)
            {
                var top = containers.Pop();
                containers.Push((true, top.ArrayIndex + 1, top.Path, top.StartChar));
            }
            pendingProperty = null;
        }

        while (reader.Read())
        {
            if (++tokensRead % 4096 == 0)
                cancellation.ThrowIfCancellationRequested();
            int startByte = (int)reader.TokenStartIndex;
            int endByte = (int)reader.BytesConsumed;
            int startChar = byteToChar[Math.Clamp(startByte, 0, utf8.Length)];
            int endChar = byteToChar[Math.Clamp(endByte, 0, utf8.Length)];
            switch (reader.TokenType)
            {
                case JsonTokenType.PropertyName:
                    pendingProperty = reader.GetString();
                    break;
                case JsonTokenType.StartObject:
                case JsonTokenType.StartArray:
                    string path = CurrentPath();
                    pendingProperty = null;
                    containers.Push((reader.TokenType == JsonTokenType.StartArray, 0, path, startChar));
                    break;
                case JsonTokenType.EndObject:
                case JsonTokenType.EndArray:
                    if (containers.Count > 0)
                    {
                        var finished = containers.Pop();
                        if (result.Count < MaxLeaves * 4)
                            result[finished.Path] = (finished.StartChar, Math.Max(0, endChar - finished.StartChar));
                        AdvanceParentArray();
                    }
                    break;
                case JsonTokenType.String:
                case JsonTokenType.Number:
                case JsonTokenType.True:
                case JsonTokenType.False:
                case JsonTokenType.Null:
                    string leafPath = CurrentPath();
                    if (result.Count < MaxLeaves * 4)
                        result[leafPath] = (startChar, Math.Max(0, endChar - startChar));
                    AdvanceParentArray();
                    break;
            }
        }
        return result;
    }

    private static int[] BuildByteToCharMap(string text, int utf8ByteLength)
    {
        var map = new int[utf8ByteLength + 1];
        int bytePos = 0;
        for (int charPos = 0; charPos < text.Length; charPos++)
        {
            char c = text[charPos];
            int charByteCount;
            if (char.IsHighSurrogate(c) && charPos + 1 < text.Length && char.IsLowSurrogate(text[charPos + 1]))
            {
                charByteCount = 4;
                for (int b = 0; b < charByteCount && bytePos + b < map.Length; b++)
                    map[bytePos + b] = charPos;
                bytePos += charByteCount;
                charPos++;
                continue;
            }
            charByteCount = c <= 0x7F ? 1 : c <= 0x7FF ? 2 : 3;
            for (int b = 0; b < charByteCount && bytePos + b < map.Length; b++)
                map[bytePos + b] = charPos;
            bytePos += charByteCount;
        }
        map[Math.Min(bytePos, utf8ByteLength)] = text.Length;
        return map;
    }
}
