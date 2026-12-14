using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using LibCpp2IL.BinaryStructures;
#if NET6_0_OR_GREATER
using System.Text.Json;
#endif

namespace LibCpp2IL.Petit;

/// <summary>
/// Represents a single resolved metadata usage slot inside <c>g_MetadataUsages</c>.
/// </summary>
public readonly record struct PetitUsageSlot(ulong SlotVa, uint Kind, uint Index, uint RawVal);

public readonly record struct PetitRgctxRange(int Start, int Count);

public readonly record struct PetitRgctxEntry(int Kind, int Index, int Rank);

public readonly record struct PetitConstrainedRgctxEntry(int TypeIndex, int MethodKind, int MethodIndex);

public sealed class PetitRgctxTable
{
    public IReadOnlyDictionary<int, PetitRgctxRange> TypeRanges { get; }
    public IReadOnlyDictionary<int, PetitRgctxRange> MethodRanges { get; }
    public PetitRgctxEntry[] Entries { get; }
    public PetitConstrainedRgctxEntry[] Constrained { get; }

    private readonly ConcurrentDictionary<int, Il2CppRGCTXDefinition[]> _typeCache = new();
    private readonly ConcurrentDictionary<int, Il2CppRGCTXDefinition[]> _methodCache = new();

    public PetitRgctxTable(
        IReadOnlyDictionary<int, PetitRgctxRange> typeRanges,
        IReadOnlyDictionary<int, PetitRgctxRange> methodRanges,
        PetitRgctxEntry[] entries,
        PetitConstrainedRgctxEntry[] constrained)
    {
        TypeRanges = typeRanges;
        MethodRanges = methodRanges;
        Entries = entries;
        Constrained = constrained;
    }

    public Il2CppRGCTXDefinition[] GetTypeRgctXs(LibCpp2IlContext owningContext, int typeDefIndex) =>
        _typeCache.GetOrAdd(typeDefIndex, idx =>
            TypeRanges.TryGetValue(idx, out var range) ? BuildSlice(owningContext, range) : []);

    public Il2CppRGCTXDefinition[] GetMethodRgctXs(LibCpp2IlContext owningContext, int methodDefIndex) =>
        _methodCache.GetOrAdd(methodDefIndex, idx =>
            MethodRanges.TryGetValue(idx, out var range) ? BuildSlice(owningContext, range) : []);

    private Il2CppRGCTXDefinition[] BuildSlice(LibCpp2IlContext owningContext, PetitRgctxRange range)
    {
        if (range.Count <= 0 || range.Start < 0 || range.Start + range.Count > Entries.Length)
            return [];

        var result = new Il2CppRGCTXDefinition[range.Count];
        for (var i = 0; i < range.Count; i++)
        {
            var e = Entries[range.Start + i];
            if ((Il2CppRGCTXDataType)e.Kind == Il2CppRGCTXDataType.IL2CPP_RGCTX_DATA_CONSTRAINED
                && e.Index >= 0
                && e.Index < Constrained.Length)
            {
                var c = Constrained[e.Index];
                result[i] = Il2CppRGCTXDefinition.CreateSynthetic(
                    owningContext,
                    Il2CppRGCTXDataType.IL2CPP_RGCTX_DATA_CONSTRAINED,
                    c.TypeIndex,
                    arrayRank: 0,
                    constrainedMethodKind: c.MethodKind,
                    constrainedMethodIndex: c.MethodIndex);
            }
            else
            {
                result[i] = Il2CppRGCTXDefinition.CreateSynthetic(
                    owningContext,
                    (Il2CppRGCTXDataType)e.Kind,
                    e.Index,
                    arrayRank: e.Rank);
            }
        }

        return result;
    }
}

/// <summary>
/// Optional runtime struct offset overrides provided by <c>cpp2il_bridge.json</c> for custom IL2CPP layouts.
/// </summary>
public sealed class PetitClassOffsets
{
    public int? InitialisedFlag { get; init; }
    public int? StaticFields { get; init; }
    public int? VTable { get; init; }
    public int? ClassRgctxData { get; init; }
    public int? MethodInfoKlass { get; init; }
    public int? MethodInfoRgctxData { get; init; }
    public int? VirtualInvokeMethodPtr { get; init; }
    public int? VirtualInvokeMethodInfo { get; init; }
    public int? VirtualInvokeDataSize { get; init; }
    public int? DelegateInvokeImpl { get; init; }
    public int? ArrayLength { get; init; }
    public int? ArrayElements { get; init; }

    internal static PetitClassOffsets FromDictionary(IReadOnlyDictionary<string, long> raw)
    {
        int? Get(string key) => raw.TryGetValue(key, out var val) ? checked((int)val) : null;
        return new PetitClassOffsets
        {
            InitialisedFlag = Get("cctor_finished") ?? Get("initialised_flag"),
            StaticFields = Get("static_fields"),
            VTable = Get("vtable"),
            ClassRgctxData = Get("rgctx_data") ?? Get("class_rgctx_data"),
            MethodInfoKlass = Get("method_info_klass") ?? Get("klass_in_method_info"),
            MethodInfoRgctxData = Get("method_rgctx_data") ?? Get("method_info_rgctx_data"),
            VirtualInvokeMethodPtr = Get("virtual_invoke_method_ptr"),
            VirtualInvokeMethodInfo = Get("virtual_invoke_method_info"),
            VirtualInvokeDataSize = Get("virtual_invoke_data_size"),
            DelegateInvokeImpl = Get("delegate_invoke_impl"),
            ArrayLength = Get("array_length"),
            ArrayElements = Get("array_elements"),
        };
    }
}

/// <summary>
/// Deserialized <c>cpp2il_bridge.json</c> sidecar containing pre-decoded hybrid v27/v29 slot mappings
/// and runtime helper virtual addresses.
/// </summary>
public sealed class PetitBridgeData
{
    public int SchemaVersion { get; }
    public ulong ImageBase { get; }
    public ulong GMetadataUsagesVa { get; }
    public int GMetadataUsagesCount { get; }
    public ulong SStringLiteralTableVa { get; }
    public int SStringLiteralCount { get; }
    public IReadOnlyDictionary<string, ulong> KeyFunctions { get; }
    public PetitClassOffsets ClassOffsets { get; }
    public IReadOnlyDictionary<ulong, PetitUsageSlot> UsageSlotsByVa { get; }
    public IReadOnlyDictionary<ulong, int> StringSlotsByVa { get; }
    public IReadOnlyDictionary<uint, ulong[]> MethodInitLists { get; }
    public PetitRgctxTable? Rgctx { get; }

    public PetitBridgeData(
        int schemaVersion,
        ulong imageBase,
        ulong gMetadataUsagesVa,
        int gMetadataUsagesCount,
        ulong sStringLiteralTableVa,
        int sStringLiteralCount,
        IReadOnlyDictionary<string, ulong> keyFunctions,
        PetitClassOffsets classOffsets,
        IReadOnlyDictionary<ulong, PetitUsageSlot> usageSlotsByVa,
        IReadOnlyDictionary<ulong, int> stringSlotsByVa,
        IReadOnlyDictionary<uint, ulong[]> methodInitLists,
        PetitRgctxTable? rgctx = null)
    {
        SchemaVersion = schemaVersion;
        ImageBase = imageBase;
        GMetadataUsagesVa = gMetadataUsagesVa;
        GMetadataUsagesCount = gMetadataUsagesCount;
        SStringLiteralTableVa = sStringLiteralTableVa;
        SStringLiteralCount = sStringLiteralCount;
        KeyFunctions = keyFunctions;
        ClassOffsets = classOffsets;
        UsageSlotsByVa = usageSlotsByVa;
        StringSlotsByVa = stringSlotsByVa;
        MethodInitLists = methodInitLists;
        Rgctx = rgctx;
    }

    public bool TryGetUsage(ulong va, out PetitUsageSlot slot) => UsageSlotsByVa.TryGetValue(va, out slot);

    public bool TryGetStringLiteralIndex(ulong va, out int literalIndex) => StringSlotsByVa.TryGetValue(va, out literalIndex);

    public bool TryGetKeyFunction(string name, out ulong va) => KeyFunctions.TryGetValue(name, out va);

    /// <summary>
    /// Resolves an explicit <c>--petit-bridge</c> path, or auto-discovers <c>cpp2il_bridge.json</c>
    /// beside <paramref name="binaryPath"/> when present.
    /// </summary>
    public static string? ResolveBridgePath(string? binaryPath, string? explicitBridgePath)
    {
        if (!string.IsNullOrWhiteSpace(explicitBridgePath))
        {
            if (!File.Exists(explicitBridgePath))
                throw new FileNotFoundException($"Petit bridge file not found: {explicitBridgePath}", explicitBridgePath);
            return Path.GetFullPath(explicitBridgePath);
        }

        if (string.IsNullOrWhiteSpace(binaryPath))
            return null;

        var dir = Path.GetDirectoryName(Path.GetFullPath(binaryPath));
        if (string.IsNullOrEmpty(dir))
            return null;

        var candidate = Path.Combine(dir, "cpp2il_bridge.json");
        return File.Exists(candidate) ? candidate : null;
    }

    public static PetitBridgeData LoadFromFile(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException($"Petit bridge file not found: {path}", path);

        using var stream = File.OpenRead(path);
        return LoadFromStream(stream);
    }

    public static PetitBridgeData LoadFromJson(string json)
    {
#if NET6_0_OR_GREATER
        using var doc = JsonDocument.Parse(json);
        return ParseRoot(doc.RootElement);
#else
        throw new NotSupportedException("Loading Petit bridge JSON requires .NET 6.0 or newer.");
#endif
    }

    public static PetitBridgeData LoadFromStream(Stream stream)
    {
#if NET6_0_OR_GREATER
        using var doc = JsonDocument.Parse(stream);
        return ParseRoot(doc.RootElement);
#else
        throw new NotSupportedException("Loading Petit bridge JSON requires .NET 6.0 or newer.");
#endif
    }

#if NET6_0_OR_GREATER
    private static PetitBridgeData ParseRoot(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Petit bridge JSON root must be an object.");

        var schemaVersion = GetOptionalInt(root, "schema_version", 1);
        var imageBase = GetRequiredUInt64(root, "image_base");
        var usagesVa = GetOptionalUInt64(root, "g_metadata_usages_va", 0);
        var usagesCount = GetOptionalInt(root, "g_metadata_usages_count", 0);
        var strTableVa = GetOptionalUInt64(root, "s_string_literal_table_va", 0);
        var strCount = GetOptionalInt(root, "s_string_literal_count", 0);

        var keyFunctions = new Dictionary<string, ulong>(StringComparer.Ordinal);
        if (root.TryGetProperty("key_functions", out var kfElem) && kfElem.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in kfElem.EnumerateObject())
            {
                var addr = ParseUInt64(prop.Value, prop.Name);
                if (addr != 0)
                    keyFunctions[prop.Name] = addr;
            }
        }

        var rawOffsets = new Dictionary<string, long>(StringComparer.Ordinal);
        if (root.TryGetProperty("il2cpp_class_offsets", out var offElem) && offElem.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in offElem.EnumerateObject())
                rawOffsets[prop.Name] = ParseInt64(prop.Value, prop.Name);
        }

        var usageSlots = new Dictionary<ulong, PetitUsageSlot>();
        if (root.TryGetProperty("usage_slots", out var usageArr) && usageArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in usageArr.EnumerateArray())
            {
                var slotVa = GetRequiredUInt64(item, "slot_va");
                var kind = checked((uint)GetRequiredUInt64(item, "kind"));
                var index = checked((uint)GetRequiredUInt64(item, "index"));
                var rawVal = checked((uint)GetOptionalUInt64(item, "raw_val", 0));
                usageSlots[slotVa] = new PetitUsageSlot(slotVa, kind, index, rawVal);
            }
        }

        var stringSlots = new Dictionary<ulong, int>();
        if (root.TryGetProperty("string_slots", out var strArr) && strArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in strArr.EnumerateArray())
            {
                var slotVa = GetRequiredUInt64(item, "slot_va");
                var literalIndex = checked((int)ParseInt64(GetRequiredProperty(item, "literal_index"), "literal_index"));
                stringSlots[slotVa] = literalIndex;
            }
        }

        var initLists = new Dictionary<uint, ulong[]>();
        if (root.TryGetProperty("method_init_lists", out var initElem) && initElem.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in initElem.EnumerateObject())
            {
                var listId = (uint)ParseUInt64String(prop.Name, "method_init_lists key");
                if (prop.Value.ValueKind != JsonValueKind.Array)
                    continue;
                var list = new ulong[prop.Value.GetArrayLength()];
                var i = 0;
                foreach (var entry in prop.Value.EnumerateArray())
                    list[i++] = ParseUInt64(entry, $"method_init_lists[{prop.Name}]");
                initLists[listId] = list;
            }
        }

        PetitRgctxTable? rgctxTable = null;
        if (root.TryGetProperty("rgctx", out var rgctxElem) && rgctxElem.ValueKind == JsonValueKind.Object)
            rgctxTable = ParseRgctx(rgctxElem);

        return new PetitBridgeData(
            schemaVersion,
            imageBase,
            usagesVa,
            usagesCount,
            strTableVa,
            strCount,
            keyFunctions,
            PetitClassOffsets.FromDictionary(rawOffsets),
            usageSlots,
            stringSlots,
            initLists,
            rgctxTable);
    }

    private static PetitRgctxTable ParseRgctx(JsonElement obj)
    {
        static Dictionary<int, PetitRgctxRange> ParseRanges(JsonElement parent, string propName)
        {
            var dict = new Dictionary<int, PetitRgctxRange>();
            if (!parent.TryGetProperty(propName, out var rangesElem) || rangesElem.ValueKind != JsonValueKind.Object)
                return dict;
            foreach (var prop in rangesElem.EnumerateObject())
            {
                if (prop.Value.ValueKind != JsonValueKind.Array || prop.Value.GetArrayLength() < 2)
                    continue;
                var ownerId = checked((int)ParseInt64String(prop.Name, propName));
                var e = prop.Value.EnumerateArray();
                e.MoveNext();
                var start = checked((int)ParseInt64(e.Current, $"{propName}.start"));
                e.MoveNext();
                var count = checked((int)ParseInt64(e.Current, $"{propName}.count"));
                dict[ownerId] = new PetitRgctxRange(start, count);
            }
            return dict;
        }

        var typeRanges = ParseRanges(obj, "type_ranges");
        var methodRanges = ParseRanges(obj, "method_ranges");

        var entriesList = new List<PetitRgctxEntry>();
        if (obj.TryGetProperty("entries", out var entriesElem) && entriesElem.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in entriesElem.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Array || item.GetArrayLength() < 2)
                    continue;
                var e = item.EnumerateArray();
                e.MoveNext();
                var kind = checked((int)ParseInt64(e.Current, "rgctx.entry.kind"));
                e.MoveNext();
                var index = checked((int)ParseInt64(e.Current, "rgctx.entry.index"));
                var rank = e.MoveNext() ? checked((int)ParseInt64(e.Current, "rgctx.entry.rank")) : 0;
                entriesList.Add(new PetitRgctxEntry(kind, index, rank));
            }
        }

        var constrainedList = new List<PetitConstrainedRgctxEntry>();
        if (obj.TryGetProperty("constrained", out var constrElem) && constrElem.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in constrElem.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Array || item.GetArrayLength() < 3)
                    continue;
                var e = item.EnumerateArray();
                e.MoveNext();
                var typeIdx = checked((int)ParseInt64(e.Current, "rgctx.constrained.type_index"));
                e.MoveNext();
                var mKind = checked((int)ParseInt64(e.Current, "rgctx.constrained.method_kind"));
                e.MoveNext();
                var mIdx = checked((int)ParseInt64(e.Current, "rgctx.constrained.method_index"));
                constrainedList.Add(new PetitConstrainedRgctxEntry(typeIdx, mKind, mIdx));
            }
        }

        return new PetitRgctxTable(typeRanges, methodRanges, entriesList.ToArray(), constrainedList.ToArray());
    }

    private static JsonElement GetRequiredProperty(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var elem))
            throw new InvalidDataException($"Petit bridge missing required property '{name}'.");
        return elem;
    }

    private static ulong GetRequiredUInt64(JsonElement obj, string name) =>
        ParseUInt64(GetRequiredProperty(obj, name), name);

    private static ulong GetOptionalUInt64(JsonElement obj, string name, ulong defaultValue) =>
        obj.TryGetProperty(name, out var elem) && elem.ValueKind != JsonValueKind.Null
            ? ParseUInt64(elem, name)
            : defaultValue;

    private static int GetOptionalInt(JsonElement obj, string name, int defaultValue) =>
        obj.TryGetProperty(name, out var elem) && elem.ValueKind != JsonValueKind.Null
            ? checked((int)ParseInt64(elem, name))
            : defaultValue;

    private static ulong ParseUInt64(JsonElement elem, string fieldName) => elem.ValueKind switch
    {
        JsonValueKind.Number => elem.GetUInt64(),
        JsonValueKind.String => ParseUInt64String(elem.GetString()!, fieldName),
        _ => throw new InvalidDataException($"Expected integer or hex string for '{fieldName}', got {elem.ValueKind}."),
    };

    private static long ParseInt64(JsonElement elem, string fieldName) => elem.ValueKind switch
    {
        JsonValueKind.Number => elem.GetInt64(),
        JsonValueKind.String => ParseInt64String(elem.GetString()!, fieldName),
        _ => throw new InvalidDataException($"Expected integer or hex string for '{fieldName}', got {elem.ValueKind}."),
    };

    private static ulong ParseUInt64String(string text, string fieldName)
    {
        var trimmed = text.Trim();
        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            if (ulong.TryParse(trimmed.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hexVal))
                return hexVal;
        }
        else if (ulong.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var decVal))
        {
            return decVal;
        }

        throw new InvalidDataException($"Invalid integer/hex literal '{text}' for '{fieldName}'.");
    }

    private static long ParseInt64String(string text, string fieldName)
    {
        var trimmed = text.Trim();
        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            if (long.TryParse(trimmed.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hexVal))
                return hexVal;
        }
        else if (long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var decVal))
        {
            return decVal;
        }

        throw new InvalidDataException($"Invalid signed integer/hex literal '{text}' for '{fieldName}'.");
    }
#endif
}
