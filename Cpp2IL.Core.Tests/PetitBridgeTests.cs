using System;
using System.Collections.Generic;
using System.Linq;
using AsmResolver.DotNet;
using AsmResolver.DotNet.Signatures;
using AsmResolver.PE.DotNet.Cil;
using AsmResolver.PE.DotNet.Metadata.Tables;
using Cpp2IL.Core.Analysis;
using Cpp2IL.Core.Graphs;
using Cpp2IL.Core.ISIL;
using Cpp2IL.Core.Model.Contexts;
using Cpp2IL.Core.Utils;
using LibCpp2IL;
using LibCpp2IL.BinaryStructures;
using LibCpp2IL.Metadata;
using LibCpp2IL.Petit;
using ReflectionMethodAttributes = System.Reflection.MethodAttributes;

namespace Cpp2IL.Core.Tests;

public class PetitBridgeTests
{
    [SetUp]
    public void Setup()
    {
        Cpp2IlApi.ResetInternalState();
        TestGameLoader.LoadSimple2019Game();
    }

    [Test]
    public void LoadFromJson_ParsesPetitSlotsOffsetsAndKeyFunctions()
    {
        const string json = """
            {
              "schema_version": 1,
              "image_base": "0x180000000",
              "g_metadata_usages_va": "0x1850ccb70",
              "g_metadata_usages_count": 3,
              "s_string_literal_table_va": "0x185271ec0",
              "s_string_literal_count": 1,
              "key_functions": {
                "il2cpp_codegen_initialize_method": "0x18000bcd0",
                "SzArrayNew": "0x180e5d7e0"
              },
              "il2cpp_class_offsets": {
                "initialised_flag": 16,
                "cctor_finished": 32,
                "static_fields": 56,
                "class_rgctx_data": 64,
                "method_info_rgctx_data": 16,
                "method_info_klass": 40,
                "virtual_invoke_method_ptr": 0,
                "virtual_invoke_method_info": 8,
                "virtual_invoke_data_size": 16,
                "delegate_invoke_impl": 24,
                "array_length": 24,
                "array_elements": 32,
                "vtable": 296
              },
              "usage_slots": [
                { "slot_va": "0x1850ccb70", "kind": 1, "index": 12, "raw_val": "0x1000000c" },
                { "slot_va": "0x1850ccb80", "kind": 8, "index": 34, "raw_val": "0x80000022" }
              ],
              "string_slots": [
                { "slot_va": "0x185271ec0", "literal_index": 0 }
              ],
              "method_init_lists": {
                "7": [ "0x1850ccb70", "0x185271ec0" ]
              }
            }
            """;

        var bridge = PetitBridgeData.LoadFromJson(json);

        Assert.Multiple(() =>
        {
            Assert.That(bridge.ImageBase, Is.EqualTo(0x180000000UL));
            Assert.That(bridge.GMetadataUsagesCount, Is.EqualTo(3));
            Assert.That(bridge.TryGetUsage(0x1850ccb80UL, out var slot), Is.True);
            Assert.That(slot.Kind, Is.EqualTo(8U));
            Assert.That(slot.Index, Is.EqualTo(34U));
            Assert.That(bridge.TryGetStringLiteralIndex(0x185271ec0UL, out var litIdx), Is.True);
            Assert.That(litIdx, Is.EqualTo(0));
            Assert.That(bridge.TryGetKeyFunction("SzArrayNew", out var szVa), Is.True);
            Assert.That(szVa, Is.EqualTo(0x180e5d7e0UL));
            Assert.That(bridge.ClassOffsets.InitialisedFlag, Is.EqualTo(32));
            Assert.That(bridge.ClassOffsets.StaticFields, Is.EqualTo(56));
            Assert.That(bridge.ClassOffsets.VTable, Is.EqualTo(296));
            Assert.That(bridge.ClassOffsets.DelegateInvokeImpl, Is.EqualTo(24));
            Assert.That(bridge.MethodInitLists[7], Is.EqualTo(new[] { 0x1850ccb70UL, 0x185271ec0UL }));
        });
    }

    [Test]
    public void AppContext_UsesPetitBridgeForClassOffsetsAndKeyFunctions()
    {
        var appContext = Cpp2IlApi.CurrentAppContext!;
        const string json = """
            {
              "image_base": "0x180000000",
              "key_functions": {
                "il2cpp_codegen_initialize_method": "0x18000bcd0",
                "il2cpp_codegen_object_new": "0x180e231c0",
                "SzArrayNew": "0x180e5d7e0"
              },
              "il2cpp_class_offsets": {
                "cctor_finished": 32,
                "static_fields": 56,
                "class_rgctx_data": 64,
                "method_info_rgctx_data": 16,
                "method_info_klass": 40,
                "delegate_invoke_impl": 24,
                "vtable": 296
              }
            }
            """;
        appContext.LibCpp2IlContext.PetitBridge = PetitBridgeData.LoadFromJson(json);

        Assert.Multiple(() =>
        {
            Assert.That(Il2CppClassUsefulOffsets.GetInitialisedFlagOffset(appContext), Is.EqualTo(32U));
            Assert.That(Il2CppClassUsefulOffsets.GetStaticFieldsOffset(appContext), Is.EqualTo(56U));
            Assert.That(Il2CppClassUsefulOffsets.GetClassRgctxDataOffset(appContext), Is.EqualTo(64U));
            Assert.That(Il2CppClassUsefulOffsets.GetMethodRgctxOffset(appContext), Is.EqualTo(16U));
            Assert.That(Il2CppClassUsefulOffsets.GetMethodInfoKlassOffset(appContext), Is.EqualTo(40U));
            Assert.That(Il2CppClassUsefulOffsets.GetDelegateInvokeImplOffset(appContext), Is.EqualTo(24U));
            Assert.That(Il2CppClassUsefulOffsets.GetVtableOffset(appContext), Is.EqualTo(296U));
        });

        var kf = appContext.GetOrCreateKeyFunctionAddresses();
        Assert.Multiple(() =>
        {
            Assert.That(kf.il2cpp_codegen_initialize_method, Is.EqualTo(0x18000bcd0UL));
            Assert.That(kf.il2cpp_codegen_object_new, Is.EqualTo(0x180e231c0UL));
            Assert.That(kf.SzArrayNew, Is.EqualTo(0x180e5d7e0UL));
        });
    }

    [Test]
    public void EmptyArrayUsageKind8_LowersToNewArrZeroAndValidCil()
    {
        var appContext = Cpp2IlApi.CurrentAppContext!;
        var libContext = appContext.LibCpp2IlContext;

        var szArrayTypeIdx = -1;
        for (var i = 0; i < libContext.Binary.NumTypes; i++)
        {
            var il2cppType = libContext.Binary.GetType(Il2CppVariableWidthIndex<Il2CppType>.MakeTemporaryForFixedWidthUsage(i));
            if (il2cppType.Type == Il2CppTypeEnum.IL2CPP_TYPE_SZARRAY)
            {
                szArrayTypeIdx = i;
                break;
            }
        }
        Assert.That(szArrayTypeIdx, Is.GreaterThanOrEqualTo(0), "Test binary should contain at least one SZARRAY type");

        const ulong slotVa = 0x1850ccff8UL;
        var json = $$"""
            {
              "image_base": "0x180000000",
              "g_metadata_usages_va": "0x1850cc000",
              "g_metadata_usages_count": 2000,
              "usage_slots": [
                { "slot_va": "0x{{slotVa:x}}", "kind": 8, "index": {{szArrayTypeIdx}}, "raw_val": "0x{{(0x80000000U | (uint)szArrayTypeIdx):x}}" }
              ]
            }
            """;
        libContext.PetitBridge = PetitBridgeData.LoadFromJson(json);

        Assert.Multiple(() =>
        {
            Assert.That(libContext.GetRawTypeGlobalByAddress(slotVa)!.Type, Is.EqualTo(MetadataUsageType.EmptyArray));
            Assert.That(libContext.GetTypeGlobalByAddress(slotVa), Is.Null);
            Assert.That(libContext.GetEmptyArrayGlobalByAddress(slotVa)!.Type, Is.EqualTo(MetadataUsageType.EmptyArray));
        });

        var szContext = (SzArrayTypeAnalysisContext)appContext.ResolveIl2CppType(
            libContext.GetEmptyArrayGlobalByAddress(slotVa)!.AsType())!;

        var systemObject = appContext.SystemTypes.SystemObjectType;
        var methodContext = new InjectedMethodAnalysisContext(
            systemObject,
            "MakeEmptyArray",
            szContext,
            ReflectionMethodAttributes.Public | ReflectionMethodAttributes.Static,
            []);

        var reg = new Register(null, "rax");
        var moveInsn = new Instruction(0, OpCode.Move, reg, new MemoryOperand(addend: unchecked((long)slotVa)));
        var retInsn = new Instruction(1, OpCode.Return, reg);

        methodContext.ControlFlowGraph = new ISILControlFlowGraph([moveInsn, retInsn]);
        methodContext.ParameterLocals = [];
        methodContext.AnalysisWarnings = [];

        LocalVariables.CreateAll(methodContext);
        MetadataResolver.ResolveAll(methodContext);
        LocalVariables.ResolveTypesAndFields(methodContext);
        SsaForm.Remove(methodContext);

        Assert.That(moveInsn.OpCode, Is.EqualTo(OpCode.NewArr));
        Assert.That(moveInsn.Operands[1], Is.TypeOf<SzArrayTypeAnalysisContext>());
        Assert.That(((LocalVariable)moveInsn.Operands[0]).Type, Is.InstanceOf<SzArrayTypeAnalysisContext>());

        var module = new ModuleDefinition("Test.dll", new AssemblyReference("mscorlib", new Version(4, 0, 0, 0)));
        var typeDef = new TypeDefinition("Cpp2IL.Core.Tests", "EmptyArrayTestType", TypeAttributes.Class | TypeAttributes.Public);
        module.TopLevelTypes.Add(typeDef);

        if (szContext.ElementType.GetExtraData<TypeDefinition>("AsmResolverType") == null)
        {
            var elemDef = new TypeDefinition("System", "Int32", TypeAttributes.Public | TypeAttributes.Sealed);
            module.TopLevelTypes.Add(elemDef);
            szContext.ElementType.PutExtraData("AsmResolverType", elemDef);
        }

        if (systemObject.GetExtraData<TypeDefinition>("AsmResolverType") == null)
        {
            var objDef = new TypeDefinition("System", "Object", TypeAttributes.Public);
            module.TopLevelTypes.Add(objDef);
            systemObject.PutExtraData("AsmResolverType", objDef);
        }

        var methodDef = new MethodDefinition(
            "MakeEmptyArray",
            MethodAttributes.Public | MethodAttributes.Static,
            MethodSignature.CreateStatic(module.CorLibTypeFactory.Object));
        typeDef.Methods.Add(methodDef);

        IlGenerator.GenerateIl(methodContext, methodDef);
        var il = methodDef.CilMethodBody!.Instructions;

        var ldcZeroIndex = -1;
        var newarrIndex = -1;
        for (var i = 0; i < il.Count; i++)
        {
            var insn = il[i];
            if (ldcZeroIndex < 0 && (insn.OpCode == CilOpCodes.Ldc_I4_0 || (insn.OpCode == CilOpCodes.Ldc_I4 && insn.Operand is 0)))
                ldcZeroIndex = i;
            else if (newarrIndex < 0 && insn.OpCode == CilOpCodes.Newarr)
                newarrIndex = i;
        }

        Assert.That(ldcZeroIndex, Is.GreaterThanOrEqualTo(0));
        Assert.That(newarrIndex, Is.GreaterThan(ldcZeroIndex));
    }

    [Test]
    public void RgctxBridge_ResolvesTypeMethodArrayAndConstrainedEntries()
    {
        var appContext = Cpp2IlApi.CurrentAppContext!;
        var libContext = appContext.Metadata.OwningContext;

        var methodDef = libContext.Metadata.methodDefs[0];
        var typeDef = methodDef.DeclaringType!;
        var methodContext = appContext.ResolveContextForMethod(methodDef)!;
        var elemTypeIdx = typeDef.ByvalTypeIndex.Value;
        var methodDefIdx = methodDef.MethodIndex.Value;
        var typeDefIdx = typeDef.TypeIndex.Value;

        var json = $$"""
            {
              "schema_version": 2,
              "image_base": "0x180000000",
              "g_metadata_usages_va": "0x1850cc000",
              "g_metadata_usages_count": 0,
              "s_string_literal_table_va": "0x185270000",
              "s_string_literal_count": 0,
              "il2cpp_class_offsets": {
                "class_rgctx_data": 64,
                "method_info_rgctx_data": 16,
                "method_info_klass": 40
              },
              "rgctx": {
                "type_ranges": {
                  "{{typeDefIdx}}": [0, 2]
                },
                "method_ranges": {
                  "{{methodDefIdx}}": [2, 2]
                },
                "entries": [
                  [1, {{elemTypeIdx}}, 0],
                  [2, {{elemTypeIdx}}, 0],
                  [4, {{elemTypeIdx}}, 1],
                  [5, 0, 0]
                ],
                "constrained": [
                  [{{elemTypeIdx}}, 3, {{methodDefIdx}}]
                ]
              }
            }
            """;

        libContext.PetitBridge = PetitBridgeData.LoadFromJson(json);

        var typeRgctx = typeDef.RgctXs;
        var methodRgctx = methodDef.RgctXs;
        Assert.Multiple(() =>
        {
            Assert.That(typeRgctx, Has.Length.EqualTo(2));
            Assert.That(typeRgctx[0].type, Is.EqualTo(Il2CppRGCTXDataType.IL2CPP_RGCTX_DATA_TYPE));
            Assert.That(typeRgctx[1].type, Is.EqualTo(Il2CppRGCTXDataType.IL2CPP_RGCTX_DATA_CLASS));

            Assert.That(methodRgctx, Has.Length.EqualTo(2));
            Assert.That(methodRgctx[0].type, Is.EqualTo(Il2CppRGCTXDataType.IL2CPP_RGCTX_DATA_ARRAY));
            Assert.That(methodRgctx[0].ArrayRank, Is.EqualTo(1));
            Assert.That(methodRgctx[1].type, Is.EqualTo(Il2CppRGCTXDataType.IL2CPP_RGCTX_DATA_CONSTRAINED));
        });

        var miLocal = new LocalVariable(
            "mi",
            new Register(null, "r8"),
            new RuntimeMethodInfoAnalysisContext(methodContext, methodContext.DeclaringType!.DeclaringAssembly));
        var klassLocal = new LocalVariable("klass", new Register(null, "rax"));
        var typeRgctxLocal = new LocalVariable("tRgctx", new Register(null, "rbx"));
        var methodRgctxLocal = new LocalVariable("mRgctx", new Register(null, "rcx"));
        var resolvedClassLocal = new LocalVariable("resClass", new Register(null, "rdx"));
        var resolvedArrayLocal = new LocalVariable("resArray", new Register(null, "rsi"));
        var resolvedConstrLocal = new LocalVariable("resConstr", new Register(null, "rdi"));

        var i0 = new Instruction(0, OpCode.Move, klassLocal, new MemoryOperand(miLocal, addend: 40));
        var i1 = new Instruction(1, OpCode.Move, typeRgctxLocal, new MemoryOperand(klassLocal, addend: 64));
        var i2 = new Instruction(2, OpCode.Move, resolvedClassLocal, new MemoryOperand(typeRgctxLocal, addend: 8));
        var i3 = new Instruction(3, OpCode.Move, methodRgctxLocal, new MemoryOperand(miLocal, addend: 16));
        var i4 = new Instruction(4, OpCode.Move, resolvedArrayLocal, new MemoryOperand(methodRgctxLocal, addend: 0));
        var i5 = new Instruction(5, OpCode.Move, resolvedConstrLocal, new MemoryOperand(methodRgctxLocal, addend: 8));

        var hostMethod = new InjectedMethodAnalysisContext(
            appContext.SystemTypes.SystemObjectType,
            "TestRgctxHost",
            appContext.SystemTypes.SystemVoidType,
            ReflectionMethodAttributes.Public | ReflectionMethodAttributes.Static,
            []);
        hostMethod.ControlFlowGraph = new ISILControlFlowGraph([i0, i1, i2, i3, i4, i5, new Instruction(6, OpCode.Return)]);
        hostMethod.AnalysisWarnings = [];

        Assert.That(RgctxResolver.Run(hostMethod), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(resolvedClassLocal.Type, Is.InstanceOf<RuntimeClassTypeAnalysisContext>());
            Assert.That(
                ((RuntimeClassTypeAnalysisContext)resolvedArrayLocal.Type!).RepresentedType,
                Is.InstanceOf<SzArrayTypeAnalysisContext>());
            Assert.That(
                ((RuntimeMethodInfoAnalysisContext)resolvedConstrLocal.Type!).RepresentedMethod.Definition,
                Is.EqualTo(methodDef));
        });
    }

    [Test]
    public void IndirectJumpAndAnalysisWarnings_ProduceFlowTerminatedCilBody()
    {
        var appContext = Cpp2IlApi.CurrentAppContext!;
        var systemObject = appContext.SystemTypes.SystemObjectType;

        var indirectVoid = new InjectedMethodAnalysisContext(
            systemObject,
            "IndirectVoidTail",
            appContext.SystemTypes.SystemVoidType,
            ReflectionMethodAttributes.Public | ReflectionMethodAttributes.Static,
            []);
        indirectVoid.ControlFlowGraph = new ISILControlFlowGraph([
            new Instruction(0, OpCode.IndirectJump, new Register(null, "rax"))
        ]);
        indirectVoid.AnalysisWarnings = ["sample warning after ret"];

        var module = new ModuleDefinition("Test.dll", new AssemblyReference("mscorlib", new Version(4, 0, 0, 0)));
        var typeDef = new TypeDefinition("Cpp2IL.Core.Tests", "TailTestType", TypeAttributes.Class | TypeAttributes.Public);
        module.TopLevelTypes.Add(typeDef);

        var voidDef = new MethodDefinition(
            "IndirectVoidTail",
            MethodAttributes.Public | MethodAttributes.Static,
            MethodSignature.CreateStatic(module.CorLibTypeFactory.Void));
        typeDef.Methods.Add(voidDef);

        IlGenerator.GenerateIl(indirectVoid, voidDef);
        var voidInsns = voidDef.CilMethodBody!.Instructions;
        Assert.Multiple(() =>
        {
            Assert.That(voidInsns[^1].OpCode.FlowControl, Is.EqualTo(CilFlowControl.Return));
            Assert.That(voidInsns[0].OpCode, Is.EqualTo(CilOpCodes.Ldstr));
        });

        var nonVoid = new InjectedMethodAnalysisContext(
            systemObject,
            "IndirectIntTail",
            appContext.SystemTypes.SystemInt32Type,
            ReflectionMethodAttributes.Public | ReflectionMethodAttributes.Static,
            []);
        nonVoid.ControlFlowGraph = new ISILControlFlowGraph([
            new Instruction(0, OpCode.IndirectJump, new Register(null, "rax"))
        ]);
        nonVoid.AnalysisWarnings = ["nonvoid warning"];

        var intDef = new MethodDefinition(
            "IndirectIntTail",
            MethodAttributes.Public | MethodAttributes.Static,
            MethodSignature.CreateStatic(module.CorLibTypeFactory.Int32));
        typeDef.Methods.Add(intDef);

        IlGenerator.GenerateIl(nonVoid, intDef);
        var intInsns = intDef.CilMethodBody!.Instructions;
        Assert.That(
            intInsns[^1].OpCode.FlowControl,
            Is.AnyOf(CilFlowControl.Return, CilFlowControl.Throw, CilFlowControl.Branch));

        // Verify volatile register/offset diagnostic strings collapse to constant deduplicable literals (#US 16 MiB guard)
        var unaligned = new InjectedMethodAnalysisContext(
            systemObject,
            "DiagCollapseTest",
            appContext.SystemTypes.SystemVoidType,
            ReflectionMethodAttributes.Public | ReflectionMethodAttributes.Static,
            []);
        var regRax = new Register(null, "rax");
        var r0 = new LocalVariable("v123", regRax);
        unaligned.ControlFlowGraph = new ISILControlFlowGraph([
            new Instruction(0, OpCode.Move, r0, new MemoryOperand(addend: 0x185311AB8)),
            new Instruction(1, OpCode.IndirectCall, regRax),
            new Instruction(2, OpCode.Return)
        ]);
        unaligned.AnalysisWarnings = [];
        var diagDef = new MethodDefinition(
            "DiagCollapseTest",
            MethodAttributes.Public | MethodAttributes.Static,
            MethodSignature.CreateStatic(module.CorLibTypeFactory.Void));
        typeDef.Methods.Add(diagDef);
        IlGenerator.GenerateIl(unaligned, diagDef);
        var diagStrings = Enumerable.Where(diagDef.CilMethodBody!.Instructions, i => i.OpCode == CilOpCodes.Ldstr)
            .Select(i => i.Operand as string)
            .ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(diagStrings, Does.Contain("Unmanaged memory load"));
            Assert.That(diagStrings, Does.Contain("Indirect call"));
        });
    }
}
