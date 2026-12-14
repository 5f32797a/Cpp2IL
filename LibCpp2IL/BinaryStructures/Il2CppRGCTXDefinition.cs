using System;
using LibCpp2IL.Metadata;

namespace LibCpp2IL.BinaryStructures;

public class Il2CppRGCTXDefinition : ReadableClass
{
    public Il2CppRGCTXDataType type;

    public int MethodIndex => _defData?.MethodIndex ?? _constrainedData!.MethodIndex;

    public int TypeIndex => _defData?.TypeIndex ?? _constrainedData!.TypeIndex;

    public int ArrayRank { get; private set; }

    public int? ConstrainedMethodKind { get; private set; }

    public Il2CppMethodSpec MethodSpec => OwningContext.Metadata.GetMethodSpec(MethodIndex);

    public Il2CppMethodDefinition MethodDef => OwningContext.Metadata.GetMethodDefinitionFromIndex(
        Il2CppVariableWidthIndex<Il2CppMethodDefinition>.MakeTemporaryForFixedWidthUsage(MethodIndex));

    public Il2CppType Type => OwningContext.Binary.GetType(Il2CppVariableWidthIndex<Il2CppType>.MakeTemporaryForFixedWidthUsage(TypeIndex));


    public class Il2CppRGCTXDefinitionData : ReadableClass
    {
        private int rgctxDataDummy;
        public Il2CppRGCTXDefinitionData() { }
        internal Il2CppRGCTXDefinitionData(int dummy) => rgctxDataDummy = dummy;
        public int MethodIndex => rgctxDataDummy;
        public int TypeIndex => rgctxDataDummy;
        public override void Read(ClassReadingBinaryReader reader)
        {
            rgctxDataDummy = reader.ReadInt32();
        }
    }

    public class Il2CppRGCTXConstrainedData : ReadableClass
    {
        public int _typeIndex;
        public int _encodedMethodIndex;
        public Il2CppRGCTXConstrainedData() { }
        internal Il2CppRGCTXConstrainedData(int typeIndex, int methodIndex)
        {
            _typeIndex = typeIndex;
            _encodedMethodIndex = methodIndex;
        }
        public int TypeIndex => _typeIndex;
        public int MethodIndex => _encodedMethodIndex;

        public override void Read(ClassReadingBinaryReader reader)
        {
            _typeIndex = reader.ReadInt32();
            _encodedMethodIndex = reader.ReadInt32();
        }
    }
    [Version(Min = 27.2f)]
    private Il2CppRGCTXConstrainedData? _constrainedData;

    private Il2CppRGCTXDefinitionData? _defData;

    public override void Read(ClassReadingBinaryReader reader)
    {
        if (IsAtLeast(108))
        {
            //packed down to 5 bytes now that it lives in the metadata file
            type = (Il2CppRGCTXDataType)reader.ReadByte();
            _defData = new Il2CppRGCTXDefinitionData();
            _defData.Read(reader);
            return;
        }

        type = IsLessThan(29) ? (Il2CppRGCTXDataType)reader.ReadInt32() : (Il2CppRGCTXDataType)reader.ReadInt64();
        if (IsLessThan(27.2f))
        {
            _defData = new Il2CppRGCTXDefinitionData();
            _defData.Read(reader);
        }
        else
        {
            var va = reader.ReadNUint();
            var bakPosition = reader.Position;

            reader.Position = OwningContext.Binary.MapVirtualAddressToRaw(va);

            if (type == Il2CppRGCTXDataType.IL2CPP_RGCTX_DATA_CONSTRAINED)
            {
                _constrainedData = new Il2CppRGCTXConstrainedData();
                _constrainedData.Read(reader);
            }
            else
            {
                _defData = new Il2CppRGCTXDefinitionData();
                _defData.Read(reader);
            }

            reader.Position = bakPosition;
        }
    }

    internal static Il2CppRGCTXDefinition CreateSynthetic(
        LibCpp2IlContext owningContext,
        Il2CppRGCTXDataType kind,
        int index,
        int arrayRank = 0,
        int? constrainedMethodKind = null,
        int constrainedMethodIndex = 0)
    {
        var def = new Il2CppRGCTXDefinition
        {
            OwningContext = owningContext,
            MetadataVersion = owningContext.Metadata.MetadataVersion,
            type = kind,
            ArrayRank = arrayRank,
            ConstrainedMethodKind = constrainedMethodKind,
        };
        if (kind == Il2CppRGCTXDataType.IL2CPP_RGCTX_DATA_CONSTRAINED)
            def._constrainedData = new Il2CppRGCTXConstrainedData(index, constrainedMethodIndex);
        else
            def._defData = new Il2CppRGCTXDefinitionData(index);
        return def;
    }
}
