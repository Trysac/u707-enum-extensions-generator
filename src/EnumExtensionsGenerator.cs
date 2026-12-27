using System.Globalization;
using System.Numerics;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

// RS1041, RS2008, RS1036: the project file is fixed and targets net10.0; it does not enable
// EnforceExtendedAnalyzerRules or analyzer release tracking, so those analyzer-project rules
// are suppressed here with this justification.
#pragma warning disable RS1041, RS2008, RS1036

namespace Trysac.EnumExtensionsGenerator;

/// <summary>
/// Roslyn incremental source generator that writes fast string, parse and validation methods for enums
/// marked with <c>[EnumExtensions]</c>.
/// </summary>
[Generator]
public sealed class EnumExtensionsGenerator : IIncrementalGenerator
{
    private static readonly DiagnosticDescriptor PrivateEnumDiagnostic = new(
        id: "ENX001",
        title: "Enum extensions cannot be generated for non-public enum",
        messageFormat: "Enum '{0}' must be public or internal to generate extensions",
        category: "EnumExtensionsGenerator",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly SymbolDisplayFormat TypeReferenceFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Included,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers);

    private static readonly SymbolDisplayFormat NamespaceFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers);

    /// <summary>
    /// Registers the post-initialization attribute source and the enum source output pipeline.
    /// </summary>
    /// <param name="context">The incremental generator initialization context.</param>
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        context.RegisterPostInitializationOutput(ctx =>
        {
            ctx.AddSource("EnumExtensionsAttribute.g.cs", SourceText.From(AttributeSource, Encoding.UTF8));
        });

        var results = context.SyntaxProvider.ForAttributeWithMetadataName(
            "Trysac.EnumExtensionsGenerator.EnumExtensionsAttribute",
            predicate: static (node, _) => node is EnumDeclarationSyntax,
            transform: static (ctx, _) => GetGenerationResult(ctx.TargetSymbol as INamedTypeSymbol))
            .Where(static result => result is not null)
            .Select(static (result, _) => result!);

        context.RegisterSourceOutput(results, static (spc, result) =>
        {
            if (result.Diagnostic is not null)
            {
                spc.ReportDiagnostic(result.Diagnostic);
            }

            if (result.Source is not null && result.HintName is not null)
            {
                spc.AddSource(result.HintName, SourceText.From(result.Source, Encoding.UTF8));
            }
        });
    }

    private const string AttributeSource = """
        using System;

        namespace Trysac.EnumExtensionsGenerator
        {
            [AttributeUsage(AttributeTargets.Enum, Inherited = false, AllowMultiple = false)]
            internal sealed class EnumExtensionsAttribute : Attribute
            {
            }
        }
        """;

    private static GenerationResult? GetGenerationResult(INamedTypeSymbol? enumSymbol)
    {
        if (enumSymbol is null || enumSymbol.TypeKind != TypeKind.Enum)
        {
            return null;
        }

        var effectiveAccessibility = GetEffectiveAccessibility(enumSymbol);
        if (enumSymbol.IsFileLocal || HasGenericContainingType(enumSymbol) || effectiveAccessibility is not (Accessibility.Public or Accessibility.Internal))
        {
            var diagnostic = Diagnostic.Create(PrivateEnumDiagnostic, enumSymbol.Locations.FirstOrDefault(), enumSymbol.Name);
            return new GenerationResult(diagnostic, null, null);
        }

        var underlyingType = enumSymbol.EnumUnderlyingType;
        var underlyingKeyword = GetUnderlyingTypeKeyword(underlyingType);
        if (underlyingKeyword is null)
        {
            return null;
        }

        var entries = new List<EnumEntry>();
        foreach (var field in enumSymbol.GetMembers().OfType<IFieldSymbol>())
        {
            if (!field.HasConstantValue)
            {
                continue;
            }

            var numericValue = GetBigInteger(field.ConstantValue);
            var memberValue = field.GetAttributes()
                .FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "System.Runtime.Serialization.EnumMemberAttribute")
                ?.NamedArguments
                .FirstOrDefault(argument => argument.Key == "Value")
                .Value.Value as string;
            entries.Add(new EnumEntry(field.Name, numericValue, memberValue, entries.Count));
        }

        var uniqueEntries = entries
            .GroupBy(e => e.NumericValue)
            .Select(g => g.First())
            .ToList();

        // Enum.ToString for [Flags] walks the defined values from the largest ulong bit pattern to the
        // smallest, subtracting each value that fits and prepending its name.
        var flagsEntries = uniqueEntries
            .Where(e => e.NumericValue != BigInteger.Zero)
            .OrderByDescending(e => ToRawBits(e.NumericValue))
            .ToList();

        var isFlags = enumSymbol.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.FlagsAttribute");
        var namespaceName = enumSymbol.ContainingNamespace.IsGlobalNamespace
            ? null
            : enumSymbol.ContainingNamespace.ToDisplayString(NamespaceFormat);

        var classIdentity = BuildClassIdentity(enumSymbol);
        var className = classIdentity + "Extensions";
        var hintNamespace = enumSymbol.ContainingNamespace.IsGlobalNamespace
            ? string.Empty
            : enumSymbol.ContainingNamespace.ToDisplayString() + ".";
        var hintName = SanitiseHint(hintNamespace + className) + ".g.cs";

        var model = new EnumModel(
            Namespace: namespaceName,
            Name: enumSymbol.Name,
            TypeReference: enumSymbol.ToDisplayString(TypeReferenceFormat),
            ClassName: className,
            UnderlyingType: underlyingKeyword,
            IsFlags: isFlags,
            AccessibilityKeyword: effectiveAccessibility == Accessibility.Public ? "public" : "internal",
            UniqueEntries: uniqueEntries,
            FlagsEntries: flagsEntries,
            AllEntries: entries);

        return new GenerationResult(
            Diagnostic: null,
            HintName: hintName,
            Source: GenerateExtensions(model));
    }

    private static string BuildClassIdentity(INamedTypeSymbol enumSymbol)
    {
        var parts = new List<string>();
        for (var type = enumSymbol; type is not null; type = type.ContainingType)
        {
            parts.Add(SanitiseIdentifierPart(type.Name));
        }

        parts.Reverse();
        return string.Join("_", parts);
    }

    private static string SanitiseIdentifierPart(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            sb.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');
        }

        if (sb.Length == 0)
        {
            sb.Append('_');
        }

        if (char.IsDigit(sb[0]))
        {
            sb.Insert(0, '_');
        }

        return sb.ToString();
    }

    private static string SanitiseHint(string hint)
    {
        var sb = new StringBuilder(hint.Length);
        foreach (var c in hint)
        {
            sb.Append(char.IsLetterOrDigit(c) || c is '.' or '_' ? c : '_');
        }

        return sb.ToString();
    }

    private static bool HasGenericContainingType(INamedTypeSymbol enumSymbol)
    {
        for (var type = enumSymbol.ContainingType; type is not null; type = type.ContainingType)
        {
            if (type.TypeParameters.Length > 0)
            {
                return true;
            }
        }

        return false;
    }

    private static Accessibility GetEffectiveAccessibility(INamedTypeSymbol type)
    {
        var accessibility = type.DeclaredAccessibility;
        var containing = type.ContainingType;
        while (containing is not null)
        {
            accessibility = ReduceAccessibility(accessibility, containing.DeclaredAccessibility);
            containing = containing.ContainingType;
        }

        return accessibility;
    }

    private static Accessibility ReduceAccessibility(Accessibility a, Accessibility b)
    {
        return a <= b ? a : b;
    }

    private static string? GetUnderlyingTypeKeyword(INamedTypeSymbol? type)
    {
        return type?.SpecialType switch
        {
            SpecialType.System_Byte => "byte",
            SpecialType.System_SByte => "sbyte",
            SpecialType.System_Int16 => "short",
            SpecialType.System_UInt16 => "ushort",
            SpecialType.System_Int32 => "int",
            SpecialType.System_UInt32 => "uint",
            SpecialType.System_Int64 => "long",
            SpecialType.System_UInt64 => "ulong",
            _ => null
        };
    }

    private static BigInteger GetBigInteger(object? value)
    {
        return value switch
        {
            byte b => new BigInteger(b),
            sbyte sb => new BigInteger(sb),
            short s => new BigInteger(s),
            ushort us => new BigInteger(us),
            int i => new BigInteger(i),
            uint ui => new BigInteger(ui),
            long l => new BigInteger(l),
            ulong ul => new BigInteger(ul),
            _ => throw new NotSupportedException($"Unsupported constant type: {value?.GetType()}")
        };
    }

    private static ulong ToRawBits(BigInteger value)
    {
        var limit = BigInteger.One << 64;
        var reduced = value % limit;
        if (reduced < 0)
        {
            reduced += limit;
        }

        return (ulong)reduced;
    }

    private static string GenerateExtensions(EnumModel model)
    {
        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated/>");
        sb.AppendLine("#nullable enable");
        sb.AppendLine();
        sb.AppendLine("using System;");
        sb.AppendLine("using System.Collections.Generic;");
        sb.AppendLine();

        if (model.Namespace is not null)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"namespace {model.Namespace}");
            sb.AppendLine("{");
        }

        Indent(sb, model.Namespace is not null ? 1 : 0);
        sb.AppendLine(CultureInfo.InvariantCulture, $"{model.AccessibilityKeyword} static class {model.ClassName}");
        Indent(sb, model.Namespace is not null ? 1 : 0);
        sb.AppendLine("{");

        GenerateToStringFast(sb, model);
        GenerateIsDefinedFast(sb, model);
        GenerateTryParseFast(sb, model);
        GenerateParseFast(sb, model);
        GenerateNamesProperty(sb, model);
        GenerateValuesProperty(sb, model);

        Indent(sb, model.Namespace is not null ? 1 : 0);
        sb.AppendLine("}");

        if (model.Namespace is not null)
        {
            sb.AppendLine("}");
        }

        return sb.ToString();
    }

    private static void GenerateToStringFast(StringBuilder sb, EnumModel model)
    {
        var indent = model.Namespace is not null ? 2 : 1;
        Indent(sb, indent);
        sb.AppendLine(CultureInfo.InvariantCulture, $"public static string ToStringFast(this {model.TypeReference} value, bool useMemberValue = false)");
        Indent(sb, indent);
        sb.AppendLine("{");

        if (!model.IsFlags)
        {
            GenerateNonFlagsToStringFast(sb, model, indent + 1);
        }
        else
        {
            GenerateFlagsToStringFast(sb, model, indent + 1);
        }

        Indent(sb, indent);
        sb.AppendLine("}");
        sb.AppendLine();
    }

    private static void GenerateNonFlagsToStringFast(StringBuilder sb, EnumModel model, int indent)
    {
        Indent(sb, indent);
        sb.AppendLine("if (!useMemberValue)");
        Indent(sb, indent);
        sb.AppendLine("{");
        WriteNonFlagsToStringSwitch(sb, model, indent + 1, useMemberValue: false);
        Indent(sb, indent);
        sb.AppendLine("}");
        Indent(sb, indent);
        sb.AppendLine("else");
        Indent(sb, indent);
        sb.AppendLine("{");
        WriteNonFlagsToStringSwitch(sb, model, indent + 1, useMemberValue: true);
        Indent(sb, indent);
        sb.AppendLine("}");
    }

    private static void WriteNonFlagsToStringSwitch(StringBuilder sb, EnumModel model, int indent, bool useMemberValue)
    {
        Indent(sb, indent);
        sb.AppendLine("return value switch");
        Indent(sb, indent);
        sb.AppendLine("{");
        foreach (var entry in model.UniqueEntries)
        {
            var text = useMemberValue ? entry.MemberValue ?? entry.Name : entry.Name;
            Indent(sb, indent + 1);
            sb.AppendLine(CultureInfo.InvariantCulture, $"{model.TypeReference}.{Identifier(entry.Name)} => {Literal(text)},");
        }

        Indent(sb, indent + 1);
        sb.AppendLine(CultureInfo.InvariantCulture, $"_ => (({model.UnderlyingType})value).ToString()");
        Indent(sb, indent);
        sb.AppendLine("};");
    }

    private static void GenerateFlagsToStringFast(StringBuilder sb, EnumModel model, int indent)
    {
        Indent(sb, indent);
        sb.AppendLine("if (!useMemberValue)");
        Indent(sb, indent);
        sb.AppendLine("{");
        WriteFlagsBody(sb, model, indent + 1, useMemberValue: false);
        Indent(sb, indent);
        sb.AppendLine("}");
        Indent(sb, indent);
        sb.AppendLine("else");
        Indent(sb, indent);
        sb.AppendLine("{");
        WriteFlagsBody(sb, model, indent + 1, useMemberValue: true);
        Indent(sb, indent);
        sb.AppendLine("}");
    }

    private static void WriteFlagsBody(StringBuilder sb, EnumModel model, int indent, bool useMemberValue)
    {
        Indent(sb, indent);
        sb.AppendLine("switch (value)");
        Indent(sb, indent);
        sb.AppendLine("{");
        foreach (var entry in model.UniqueEntries)
        {
            var text = useMemberValue ? entry.MemberValue ?? entry.Name : entry.Name;
            Indent(sb, indent + 1);
            sb.AppendLine(CultureInfo.InvariantCulture, $"case {model.TypeReference}.{Identifier(entry.Name)}: return {Literal(text)};");
        }

        Indent(sb, indent + 1);
        sb.AppendLine("default: break;");
        Indent(sb, indent);
        sb.AppendLine("}");

        Indent(sb, indent);
        sb.AppendLine("ulong remaining = (ulong)value;");
        Indent(sb, indent);
        sb.AppendLine("if (remaining == 0)");
        Indent(sb, indent);
        sb.AppendLine("{");
        Indent(sb, indent + 1);
        sb.AppendLine("return \"0\";");
        Indent(sb, indent);
        sb.AppendLine("}");
        Indent(sb, indent);
        sb.AppendLine("string result = string.Empty;");

        foreach (var entry in model.FlagsEntries)
        {
            var rawValue = ToRawBits(entry.NumericValue);
            var rawLiteral = string.Create(CultureInfo.InvariantCulture, $"{rawValue}UL");
            var text = useMemberValue ? entry.MemberValue ?? entry.Name : entry.Name;
            var textLiteral = Literal(text);
            Indent(sb, indent);
            sb.AppendLine(CultureInfo.InvariantCulture, $"if ((remaining & {rawLiteral}) == {rawLiteral})");
            Indent(sb, indent);
            sb.AppendLine("{");
            Indent(sb, indent + 1);
            sb.AppendLine(CultureInfo.InvariantCulture, $"remaining -= {rawLiteral};");
            Indent(sb, indent + 1);
            sb.AppendLine(CultureInfo.InvariantCulture, $"result = result.Length == 0 ? {textLiteral} : {textLiteral} + \", \" + result;");
            Indent(sb, indent);
            sb.AppendLine("}");
        }

        Indent(sb, indent);
        sb.AppendLine("if (remaining != 0)");
        Indent(sb, indent);
        sb.AppendLine("{");
        Indent(sb, indent + 1);
        sb.AppendLine(CultureInfo.InvariantCulture, $"return (({model.UnderlyingType})value).ToString();");
        Indent(sb, indent);
        sb.AppendLine("}");
        Indent(sb, indent);
        sb.AppendLine("return result;");
    }

    private static void GenerateIsDefinedFast(StringBuilder sb, EnumModel model)
    {
        var indent = model.Namespace is not null ? 2 : 1;
        Indent(sb, indent);
        sb.AppendLine(CultureInfo.InvariantCulture, $"public static bool IsDefinedFast(this {model.TypeReference} value)");
        Indent(sb, indent);
        sb.AppendLine("{");
        Indent(sb, indent + 1);
        sb.AppendLine("return value switch");
        Indent(sb, indent + 1);
        sb.AppendLine("{");
        foreach (var entry in model.UniqueEntries)
        {
            Indent(sb, indent + 2);
            sb.AppendLine(CultureInfo.InvariantCulture, $"{model.TypeReference}.{Identifier(entry.Name)} => true,");
        }

        Indent(sb, indent + 2);
        sb.AppendLine("_ => false");
        Indent(sb, indent + 1);
        sb.AppendLine("};");
        Indent(sb, indent);
        sb.AppendLine("}");
        sb.AppendLine();
    }

    private static void GenerateTryParseFast(StringBuilder sb, EnumModel model)
    {
        var indent = model.Namespace is not null ? 2 : 1;
        Indent(sb, indent);
        sb.AppendLine(CultureInfo.InvariantCulture, $"public static bool TryParseFast(this string? text, out {model.TypeReference} result)");
        Indent(sb, indent + 1);
        sb.AppendLine("=> TryParseFast(text, false, false, out result);");
        sb.AppendLine();

        Indent(sb, indent);
        sb.AppendLine(CultureInfo.InvariantCulture, $"public static bool TryParseFast(this string? text, bool ignoreCase, out {model.TypeReference} result)");
        Indent(sb, indent + 1);
        sb.AppendLine("=> TryParseFast(text, ignoreCase, false, out result);");
        sb.AppendLine();

        Indent(sb, indent);
        sb.AppendLine(CultureInfo.InvariantCulture, $"public static bool TryParseFast(this string? text, bool ignoreCase, bool useMemberValue, out {model.TypeReference} result)");
        Indent(sb, indent);
        sb.AppendLine("{");
        Indent(sb, indent + 1);
        sb.AppendLine("if (text is null)");
        Indent(sb, indent + 1);
        sb.AppendLine("{");
        Indent(sb, indent + 2);
        sb.AppendLine("result = default;");
        Indent(sb, indent + 2);
        sb.AppendLine("return false;");
        Indent(sb, indent + 1);
        sb.AppendLine("}");
        Indent(sb, indent + 1);
        sb.AppendLine("var comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;");

        foreach (var entry in model.UniqueEntries)
        {
            Indent(sb, indent + 1);
            sb.AppendLine(CultureInfo.InvariantCulture, $"if (string.Equals(text, {Literal(entry.Name)}, comparison))");
            Indent(sb, indent + 1);
            sb.AppendLine("{");
            Indent(sb, indent + 2);
            sb.AppendLine(CultureInfo.InvariantCulture, $"result = {model.TypeReference}.{Identifier(entry.Name)};");
            Indent(sb, indent + 2);
            sb.AppendLine("return true;");
            Indent(sb, indent + 1);
            sb.AppendLine("}");

            if (entry.MemberValue is not null)
            {
                Indent(sb, indent + 1);
                sb.AppendLine(CultureInfo.InvariantCulture, $"if (useMemberValue && string.Equals(text, {Literal(entry.MemberValue)}, comparison))");
                Indent(sb, indent + 1);
                sb.AppendLine("{");
                Indent(sb, indent + 2);
                sb.AppendLine(CultureInfo.InvariantCulture, $"result = {model.TypeReference}.{Identifier(entry.Name)};");
                Indent(sb, indent + 2);
                sb.AppendLine("return true;");
                Indent(sb, indent + 1);
                sb.AppendLine("}");
            }
        }

        Indent(sb, indent + 1);
        sb.AppendLine("result = default;");
        Indent(sb, indent + 1);
        sb.AppendLine("return false;");
        Indent(sb, indent);
        sb.AppendLine("}");
        sb.AppendLine();
    }

    private static void GenerateParseFast(StringBuilder sb, EnumModel model)
    {
        var indent = model.Namespace is not null ? 2 : 1;
        Indent(sb, indent);
        sb.AppendLine(CultureInfo.InvariantCulture, $"public static {model.TypeReference} ParseFast(this string? text, bool ignoreCase = false, bool useMemberValue = false)");
        Indent(sb, indent);
        sb.AppendLine("{");
        Indent(sb, indent + 1);
        sb.AppendLine("if (!TryParseFast(text, ignoreCase, useMemberValue, out var result))");
        Indent(sb, indent + 1);
        sb.AppendLine("{");
        Indent(sb, indent + 2);
        sb.AppendLine(CultureInfo.InvariantCulture, $"throw new ArgumentException($\"'{{text}}' is not a value of {model.Name}\", nameof(text));");
        Indent(sb, indent + 1);
        sb.AppendLine("}");
        Indent(sb, indent + 1);
        sb.AppendLine("return result;");
        Indent(sb, indent);
        sb.AppendLine("}");
        sb.AppendLine();
    }

    private static void GenerateNamesProperty(StringBuilder sb, EnumModel model)
    {
        var indent = model.Namespace is not null ? 2 : 1;
        Indent(sb, indent);
        var names = string.Join(", ", model.AllEntries.Select(e => Literal(e.Name)));
        sb.AppendLine(CultureInfo.InvariantCulture, $"public static IReadOnlyList<string> Names {{ get; }} = new[] {{ {names} }};");
        sb.AppendLine();
    }

    private static void GenerateValuesProperty(StringBuilder sb, EnumModel model)
    {
        var indent = model.Namespace is not null ? 2 : 1;
        Indent(sb, indent);
        var values = string.Join(", ", model.AllEntries.Select(e => $"{model.TypeReference}.{Identifier(e.Name)}"));
        sb.AppendLine(CultureInfo.InvariantCulture, $"public static IReadOnlyList<{model.TypeReference}> Values {{ get; }} = new[] {{ {values} }};");
        sb.AppendLine();
    }

    private static string Literal(string value)
    {
        return Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(value, quote: true);
    }

    private static string Identifier(string value)
    {
        return SyntaxFacts.GetKeywordKind(value) != SyntaxKind.None ? "@" + value : value;
    }

    private static void Indent(StringBuilder sb, int level)
    {
        sb.Append(new string(' ', level * 4));
    }

    private sealed record GenerationResult(Diagnostic? Diagnostic, string? HintName, string? Source);

    private sealed record EnumEntry(
        string Name,
        BigInteger NumericValue,
        string? MemberValue,
        int DeclarationOrder);

    private sealed record EnumModel(
        string? Namespace,
        string Name,
        string TypeReference,
        string ClassName,
        string UnderlyingType,
        bool IsFlags,
        string AccessibilityKeyword,
        IReadOnlyList<EnumEntry> UniqueEntries,
        IReadOnlyList<EnumEntry> FlagsEntries,
        IReadOnlyList<EnumEntry> AllEntries);
}
