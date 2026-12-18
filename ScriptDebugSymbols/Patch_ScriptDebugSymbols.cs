using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using HarmonyLib;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Emit;
using VRage.Scripting;

namespace ScriptDebugSymbols;

[HarmonyPatch]
internal static class Patch_ScriptDebugSymbols
{
    static MethodBase TargetMethod() =>
        AccessTools.AsyncMoveNext(AccessTools.Method(typeof(MyScriptCompiler), nameof(MyScriptCompiler.Compile)));

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        MethodInfo replacement = AccessTools.Method(typeof(Patch_ScriptDebugSymbols), nameof(Emit));
        Type[] signature = [.. replacement.GetParameters().Skip(1).Select(p => p.ParameterType)];

        List<CodeInstruction> code = [.. instructions];
        bool emitPatched = false, loadPatched = false;

        for (int i = 0; i < code.Count; i++)
        {
            if (
                code[i].operand is MethodInfo { Name: nameof(Compilation.Emit) } m
                && m.DeclaringType == typeof(Compilation)
                && m.GetParameters().Select(p => p.ParameterType).SequenceEqual(signature)
            )
            {
                code[i].opcode = OpCodes.Call;
                code[i].operand = replacement;
                emitPatched = true;
            }
            else if (
                code[i].opcode == OpCodes.Stfld
                && code[i].operand is FieldInfo f
                && f.Name.Contains("loadPDBs")
                && i > 0
                && code[i - 1].opcode == OpCodes.Ldc_I4_0
            )
            {
                code[i - 1].opcode = OpCodes.Ldc_I4_1;
                loadPatched = true;
            }
        }

        if (!emitPatched || !loadPatched)
            Plugin.Log($"Mod debug symbols: patch incomplete (emit={emitPatched}, loadPDBs={loadPatched})");

        return code;
    }

    static EmitResult Emit(
        Compilation compilation,
        Stream peStream,
        Stream pdbStream,
        Stream xmlDocumentationStream,
        Stream win32Resources,
        IEnumerable<ResourceDescription> manifestResources,
        EmitOptions options,
        IMethodSymbol debugEntryPoint,
        Stream sourceLinkStream,
        IEnumerable<EmbeddedText> embeddedTexts,
        Stream metadataPEStream,
        CancellationToken cancellationToken
    )
    {
        if (pdbStream is not null)
        {
            foreach (SyntaxTree tree in compilation.SyntaxTrees.ToArray())
            {
                string mapped = SourceMap.Map(tree.FilePath);
                if (mapped != tree.FilePath)
                    compilation = compilation.ReplaceSyntaxTree(tree, tree.WithFilePath(mapped));
            }

            options =
                options?.WithDebugInformationFormat(DebugInformationFormat.PortablePdb)
                ?? new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb);

            embeddedTexts ??=
            [
                .. compilation
                    .SyntaxTrees.Where(t => !string.IsNullOrEmpty(t.FilePath))
                    .GroupBy(t => t.FilePath)
                    .Select(g => (path: g.Key, text: g.First().GetText()))
                    .Where(x => x.text.CanBeEmbedded)
                    .Select(x => EmbeddedText.FromSource(x.path, x.text)),
            ];
        }

        return compilation.Emit(
            peStream,
            pdbStream,
            xmlDocumentationStream,
            win32Resources,
            manifestResources,
            options,
            debugEntryPoint,
            sourceLinkStream,
            embeddedTexts,
            metadataPEStream,
            cancellationToken
        );
    }
}

/// <summary>Makes CreateCompilation pick the OptimizationLevel.Debug options.</summary>
[HarmonyPatch(typeof(MyScriptCompiler), nameof(MyScriptCompiler.Compile))]
internal static class Patch_ScriptDebugOptions
{
    static void Prefix(ref bool enableDebugInformation) => enableDebugInformation = true;
}

