// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace Monad.Compiler;

/// <summary>One source snapshot for CLI and editor diagnostics. Project manifests
/// still own library exports and console host validation. In auto mode a compatible
/// text program keeps Text editing rules but can execute as a deferred Data graph.</summary>
public sealed class SourceProfile
{
    public SemanticModel? IntegerModel { get; }
    public DataGraph? Data { get; }
    public bool DataEditing { get; }
    public GiveBinding? Give { get; }
    public string Execution => Give != null ? "give" : Data != null || DataEditing ? "data" : IntegerModel == null ? "text" : "integer";
    public ImmutableArray<Diagnostic> Diagnostics { get; }

    public static SourceProfile Analyze(SyntaxTree tree, string selection)
    {
        ArgumentNullException.ThrowIfNull(tree);
        if (selection is not ("auto" or "integer" or "text" or "data" or "give"))
            throw new ArgumentException("Expected auto, integer, text, data or give.");
        return new(tree, selection);
    }

    private SourceProfile(SyntaxTree tree, string selection)
    {
        if (selection == "give")
        {
            Give = DataCompiler.BindGive(tree);
            Diagnostics = Give.Diagnostics;
            return;
        }
        if (selection == "integer" || selection == "auto" && !IsTextEntry(tree))
        {
            IntegerModel = SemanticModel.Create(tree);
            Diagnostics = IntegerModel.Diagnostics;
            return;
        }

        var text = selection == "data" ? null : TextCompiler.Analyze(tree);
        DataEditing = selection == "data" ||
            selection == "auto" && text!.Plan == null && UsesDataFeatures(tree);
        var data = DataEditing || selection == "auto" && text!.Plan != null
            ? DataCompiler.Analyze(tree) : null;
        Diagnostics = DataEditing ? data!.Diagnostics : text!.Diagnostics;
        if (data is { Diagnostics.IsEmpty: true }) Data = data.Graph;
    }

    private static bool IsTextEntry(SyntaxTree tree) =>
        tree.Root.Functions.Any(f => f.Name.Text == "main" && f.ReturnType?.Text == "text") &&
        !tree.Root.Types.Any(t => t.Name.Text == "text");

    // Classify the syntax even during parser recovery. A missing expression can
    // contain an inserted number token and is not evidence of integer arithmetic.
    private static bool UsesDataFeatures(SyntaxTree tree)
    {
        var functions = tree.Root.Functions.Select(f => f.Name.Text).ToHashSet(StringComparer.Ordinal);
        foreach (var node in tree.Root.DescendantNodes())
        {
            switch (node)
            {
                case FunctionSyntax fn when fn.ReturnType?.Text == "int" || fn.ParameterTypes.Any(t => t.Text == "int"):
                // With no steps to order, keep the text profile's existing serial diagnostic.
                case FunctionSyntax { SerialKeyword: not null, Body.IsEmpty: false }:
                case RegionSyntax or ConditionalReturnSyntax or BinaryExpressionSyntax or IntegerSyntax { Number.IsMissing: false }:
                    return true;
                case InvocationSyntax { IsCall: false } call when !functions.Contains(call.Name.Text):
                    if (call.Name.Text == "ReadText" ||
                        TextCatalog.Find(call.Name.Text) == null && DataCatalog.Find(call.Name.Text) != null)
                        return true;
                    break;
            }
        }
        return false;
    }
}
