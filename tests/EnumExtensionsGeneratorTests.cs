using System.Collections.Immutable;
using System.Reflection;
using FsCheck.Xunit;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Trysac.EnumExtensionsGenerator.Tests;

public sealed class EnumExtensionsGeneratorTests
{
    private static readonly CSharpCompilationOptions CompilationOptions = new(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable);

    private static (Compilation Compilation, ImmutableArray<Diagnostic> GeneratorDiagnostics) RunGenerator(string source)
    {
        var syntaxTree = CSharpSyntaxTree.ParseText(source);
        var references = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string;
        var metadataReferences = references!
            .Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path))
            .ToList();

        var compilation = CSharpCompilation.Create(
            "TestAssembly",
            new[] { syntaxTree },
            metadataReferences,
            CompilationOptions);

        var generator = new EnumExtensionsGenerator();
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: new[] { generator.AsSourceGenerator() },
            additionalTexts: null,
            parseOptions: null,
            optionsProvider: null,
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));

        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var generatorDiagnostics);
        return (outputCompilation, generatorDiagnostics);
    }

    private static Assembly CompileAndLoad(string source, out ImmutableArray<Diagnostic> generatorDiagnostics)
    {
        var (compilation, diagnostics) = RunGenerator(source);
        generatorDiagnostics = diagnostics;
        using var ms = new MemoryStream();
        var emitResult = compilation.Emit(ms);
        Assert.True(emitResult.Success, string.Join(Environment.NewLine, emitResult.Diagnostics.Select(d => d.ToString())));
        ms.Seek(0, SeekOrigin.Begin);
        return Assembly.Load(ms.ToArray());
    }

    private static T InvokeStaticMethod<T>(Assembly assembly, string typeName, string methodName, params object?[] args)
    {
        var type = assembly.GetType(typeName)!;
        var method = type.GetMethod(methodName, BindingFlags.Public | BindingFlags.Static)!;
        return (T)method.Invoke(null, args)!;
    }

    [Fact]
    public void GeneratesAllExpectedMembers()
    {
        const string source = """
            using Trysac.EnumExtensionsGenerator;
            [EnumExtensions] public enum Color { Red, Green }
            """;
        var assembly = CompileAndLoad(source, out var diagnostics);
        Assert.Empty(diagnostics);

        var colorType = assembly.GetType("Color")!;
        var extensionsType = assembly.GetType("ColorExtensions")!;
        Assert.NotNull(extensionsType.GetMethod("ToStringFast", new[] { colorType, typeof(bool) }));
        Assert.NotNull(extensionsType.GetMethod("IsDefinedFast", new[] { colorType }));
        Assert.NotNull(extensionsType.GetMethod("TryParseFast", new[] { typeof(string), colorType.MakeByRefType() }));
        Assert.NotNull(extensionsType.GetMethod("TryParseFast", new[] { typeof(string), typeof(bool), colorType.MakeByRefType() }));
        Assert.NotNull(extensionsType.GetMethod("TryParseFast", new[] { typeof(string), typeof(bool), typeof(bool), colorType.MakeByRefType() }));
        Assert.NotNull(extensionsType.GetMethod("ParseFast", new[] { typeof(string), typeof(bool), typeof(bool) }));
        var namesProperty = extensionsType.GetProperty("Names");
        Assert.NotNull(namesProperty);
        var names = (System.Collections.Generic.IReadOnlyList<string>)namesProperty!.GetValue(null)!;
        Assert.Equal(2, names.Count);
        Assert.Equal("Red", names[0]);
        Assert.Equal("Green", names[1]);

        var valuesProperty = extensionsType.GetProperty("Values");
        Assert.NotNull(valuesProperty);
        var values = (System.Collections.IList)valuesProperty!.GetValue(null)!;
        Assert.Equal(2, values.Count);
    }

    [Fact]
    public void ToStringFastReturnsNameAndNumberForUndefined()
    {
        const string source = """
            using Trysac.EnumExtensionsGenerator;
            [EnumExtensions] public enum Color { Red, Green }
            """;
        var assembly = CompileAndLoad(source, out _);

        var colorType = assembly.GetType("Color")!;
        var red = Enum.Parse(colorType, "Red");
        var green = Enum.Parse(colorType, "Green");
        var undefined = Enum.ToObject(colorType, 9);

        Assert.Equal("Red", InvokeStaticMethod<string>(assembly, "ColorExtensions", "ToStringFast", red, false));
        Assert.Equal("Green", InvokeStaticMethod<string>(assembly, "ColorExtensions", "ToStringFast", green, false));
        Assert.Equal("9", InvokeStaticMethod<string>(assembly, "ColorExtensions", "ToStringFast", undefined, false));
        Assert.Equal(undefined.ToString(), InvokeStaticMethod<string>(assembly, "ColorExtensions", "ToStringFast", undefined, false));
    }

    [Fact]
    public void UndefinedValueFromCastMatchesEnumToString()
    {
        const string source = """
            using Trysac.EnumExtensionsGenerator;
            [EnumExtensions] public enum Color { Red, Green }
            public static class Casting
            {
                public static Color Undefined() => (Color)9;
            }
            """;
        var assembly = CompileAndLoad(source, out _);

        var undefined = InvokeStaticMethod<object>(assembly, "Casting", "Undefined");
        var actual = InvokeStaticMethod<string>(assembly, "ColorExtensions", "ToStringFast", undefined, false);

        Assert.Equal("9", actual);
        Assert.Equal(undefined.ToString(), actual);
    }

    [Fact]
    public void RedValueFromCastRoundTrips()
    {
        const string source = """
            using Trysac.EnumExtensionsGenerator;
            [EnumExtensions] public enum Color { Red, Green }
            public static class Casting
            {
                public static Color Red() => Color.Red;
            }
            """;
        var assembly = CompileAndLoad(source, out _);

        var red = InvokeStaticMethod<object>(assembly, "Casting", "Red");
        Assert.Equal("Red", InvokeStaticMethod<string>(assembly, "ColorExtensions", "ToStringFast", red, false));
        Assert.Equal(red, InvokeStaticMethod<object>(assembly, "ColorExtensions", "ParseFast", "Red", false, false));
    }

    [Fact]
    public void ToStringFastUsesMemberValueWhenRequested()
    {
        const string source = """
            using System.Runtime.Serialization;
            using Trysac.EnumExtensionsGenerator;
            [EnumExtensions]
            public enum Color
            {
                [EnumMember(Value = "dark-red")]
                Red,
                Green
            }
            """;
        var assembly = CompileAndLoad(source, out _);

        var colorType = assembly.GetType("Color")!;
        var red = Enum.Parse(colorType, "Red");

        Assert.Equal("Red", InvokeStaticMethod<string>(assembly, "ColorExtensions", "ToStringFast", red, false));
        Assert.Equal("dark-red", InvokeStaticMethod<string>(assembly, "ColorExtensions", "ToStringFast", red, true));
    }

    [Fact]
    public void FlagsEnumCombinationMatchesEnumToString()
    {
        const string source = """
            using System;
            using Trysac.EnumExtensionsGenerator;
            [Flags]
            [EnumExtensions]
            public enum Permissions { None = 0, Read = 1, Write = 2 }
            """;
        var assembly = CompileAndLoad(source, out _);

        var permissionsType = assembly.GetType("Permissions")!;
        var combined = Enum.ToObject(permissionsType, 3);
        var actual = InvokeStaticMethod<string>(assembly, "PermissionsExtensions", "ToStringFast", combined, false);

        Assert.Equal("Read, Write", actual);
        Assert.Equal(combined.ToString(), actual);
        Assert.Equal(combined.ToString(), InvokeStaticMethod<string>(assembly, "PermissionsExtensions", "ToStringFast", combined, true));
    }

    [Fact]
    public void IsDefinedFastReturnsCorrectly()
    {
        const string source = """
            using Trysac.EnumExtensionsGenerator;
            [EnumExtensions] public enum Color { Red, Green }
            """;
        var assembly = CompileAndLoad(source, out _);

        var colorType = assembly.GetType("Color")!;
        Assert.True(InvokeStaticMethod<bool>(assembly, "ColorExtensions", "IsDefinedFast", Enum.Parse(colorType, "Red")));
        Assert.True(InvokeStaticMethod<bool>(assembly, "ColorExtensions", "IsDefinedFast", Enum.Parse(colorType, "Green")));
        Assert.False(InvokeStaticMethod<bool>(assembly, "ColorExtensions", "IsDefinedFast", Enum.ToObject(colorType, 9)));
    }

    [Theory]
    [InlineData("red", false, false, false)]
    [InlineData("Red", false, false, true)]
    [InlineData("RED", true, false, true)]
    [InlineData("dark-red", false, true, true)]
    public void TryParseFastHonoursCaseAndMemberValue(string text, bool ignoreCase, bool useMemberValue, bool expectedSuccess)
    {
        const string source = """
            using System.Runtime.Serialization;
            using Trysac.EnumExtensionsGenerator;
            [EnumExtensions]
            public enum Color
            {
                [EnumMember(Value = "dark-red")]
                Red,
                Green
            }
            """;
        var assembly = CompileAndLoad(source, out _);

        var result = GetOutColor(assembly, "ColorExtensions", text, ignoreCase, useMemberValue);

        if (expectedSuccess)
        {
            Assert.NotNull(result);
        }
        else
        {
            Assert.Null(result);
        }
    }

    private static object? GetOutColor(Assembly assembly, string typeName, string text, bool ignoreCase, bool useMemberValue)
    {
        var colorType = assembly.GetType("Color")!;
        var type = assembly.GetType(typeName)!;
        var method = type.GetMethod("TryParseFast", new[] { typeof(string), typeof(bool), typeof(bool), colorType.MakeByRefType() })!;
        var parameters = new object?[] { text, ignoreCase, useMemberValue, null };
        var success = (bool)method.Invoke(null, parameters)!;
        if (success)
        {
            return parameters[3];
        }

        return null;
    }

    [Theory]
    [InlineData("red", false, false, false)]
    [InlineData("Red", false, false, true)]
    [InlineData("RED", true, false, true)]
    [InlineData("dark-red", false, true, true)]
    public void ParseFastThrowsOnFailureAndReturnsOnSuccess(string text, bool ignoreCase, bool useMemberValue, bool expectedSuccess)
    {
        const string source = """
            using System.Runtime.Serialization;
            using Trysac.EnumExtensionsGenerator;
            [EnumExtensions]
            public enum Color
            {
                [EnumMember(Value = "dark-red")]
                Red,
                Green
            }
            """;
        var assembly = CompileAndLoad(source, out _);
        var colorType = assembly.GetType("Color")!;
        var red = Enum.Parse(colorType, "Red");

        if (expectedSuccess)
        {
            var result = InvokeStaticMethod<object>(assembly, "ColorExtensions", "ParseFast", text, ignoreCase, useMemberValue);
            Assert.Equal(red, result);
        }
        else
        {
            var exc = Assert.Throws<TargetInvocationException>(() =>
                InvokeStaticMethod<object>(assembly, "ColorExtensions", "ParseFast", text, ignoreCase, useMemberValue));
            var inner = Assert.IsType<ArgumentException>(exc.InnerException);
            Assert.Contains($"'{text}' is not a value of Color", inner.Message);
        }
    }

    [Fact]
    public void ParseFastErrorMessageNamesTheValue()
    {
        const string source = """
            using Trysac.EnumExtensionsGenerator;
            [EnumExtensions] public enum Color { Red, Green }
            """;
        var assembly = CompileAndLoad(source, out _);

        var exc = Assert.Throws<TargetInvocationException>(() =>
            InvokeStaticMethod<object>(assembly, "ColorExtensions", "ParseFast", "red", false, false));
        var inner = Assert.IsType<ArgumentException>(exc.InnerException);
        Assert.Contains("'red' is not a value of Color", inner.Message);
    }

    [Fact]
    public void FlagsEnumToStringMatchesEnumToStringForAllCombinations()
    {
        const string source = """
            using System;
            using Trysac.EnumExtensionsGenerator;
            [Flags]
            [EnumExtensions]
            public enum Permissions { None = 0, Read = 1, Write = 2, Execute = 4, Delete = 8 }
            """;
        var assembly = CompileAndLoad(source, out _);
        var permissionsType = assembly.GetType("Permissions")!;

        // The generated text must match Enum.ToString for every combination.
        for (int i = 0; i < 16; i++)
        {
            var value = Enum.ToObject(permissionsType, i);
            var expected = value.ToString();
            var actual = InvokeStaticMethod<string>(assembly, "PermissionsExtensions", "ToStringFast", value, false);
            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    public void FlagsEnumWithCompositeValueUsesExactName()
    {
        const string source = """
            using System;
            using Trysac.EnumExtensionsGenerator;
            [Flags]
            [EnumExtensions]
            public enum Permissions { None = 0, Read = 1, Write = 2, ReadWrite = Read | Write }
            """;
        var assembly = CompileAndLoad(source, out _);
        var permissionsType = assembly.GetType("Permissions")!;

        var composite = Enum.Parse(permissionsType, "ReadWrite");
        Assert.Equal("ReadWrite", InvokeStaticMethod<string>(assembly, "PermissionsExtensions", "ToStringFast", composite, false));

        var unnamed = Enum.ToObject(permissionsType, 5);
        Assert.Equal(unnamed.ToString(), InvokeStaticMethod<string>(assembly, "PermissionsExtensions", "ToStringFast", unnamed, false));
    }

    [Fact]
    public void DuplicateValuesReturnFirstDeclaredName()
    {
        const string source = """
            using Trysac.EnumExtensionsGenerator;
            [EnumExtensions]
            public enum SameValue { First = 1, Second = 1 }
            """;
        var assembly = CompileAndLoad(source, out _);
        var sameValueType = assembly.GetType("SameValue")!;

        Assert.Equal("First", InvokeStaticMethod<string>(assembly, "SameValueExtensions", "ToStringFast", Enum.Parse(sameValueType, "First"), false));
        Assert.Equal("First", InvokeStaticMethod<string>(assembly, "SameValueExtensions", "ToStringFast", Enum.Parse(sameValueType, "Second"), false));
    }

    [Theory]
    [InlineData("byte", "ByteEnum", "Min = byte.MinValue, Max = byte.MaxValue")]
    [InlineData("sbyte", "SByteEnum", "Min = sbyte.MinValue, Max = sbyte.MaxValue")]
    [InlineData("short", "ShortEnum", "Min = short.MinValue, Max = short.MaxValue")]
    [InlineData("ushort", "UShortEnum", "Min = ushort.MinValue, Max = ushort.MaxValue")]
    [InlineData("int", "IntEnum", "Min = int.MinValue, Max = int.MaxValue")]
    [InlineData("uint", "UIntEnum", "Min = uint.MinValue, Max = uint.MaxValue")]
    [InlineData("long", "LongEnum", "Min = long.MinValue, Max = long.MaxValue")]
    [InlineData("ulong", "ULongEnum", "Min = ulong.MinValue, Max = ulong.MaxValue")]
    public void AllUnderlyingTypesCompileAndGiveCorrectMinMax(string underlying, string enumName, string members)
    {
        var source = $@"
            using Trysac.EnumExtensionsGenerator;
            [EnumExtensions]
            public enum {enumName} : {underlying} {{ {members} }}
        ";
        var assembly = CompileAndLoad(source, out _);

        var enumType = assembly.GetType(enumName)!;
        var minValue = Enum.Parse(enumType, "Min");
        var maxValue = Enum.Parse(enumType, "Max");

        var minExpected = minValue.ToString();
        var maxExpected = maxValue.ToString();

        var extensionsType = assembly.GetType($"{enumName}Extensions")!;
        var toStringFast = extensionsType.GetMethod("ToStringFast", new[] { enumType, typeof(bool) })!;
        Assert.Equal(minExpected, toStringFast.Invoke(null, new object[] { minValue, false }));
        Assert.Equal(maxExpected, toStringFast.Invoke(null, new object[] { maxValue, false }));
    }

    [Fact]
    public void PrivateNestedEnumReportsDiagnosticAndNoSource()
    {
        const string source = """
            using Trysac.EnumExtensionsGenerator;
            public class Outer
            {
                [EnumExtensions]
                private enum Inner { A, B }
            }
            """;
        var (compilation, diagnostics) = RunGenerator(source);

        Assert.Contains(diagnostics, d => d.Id == "ENX001");
        Assert.DoesNotContain(compilation.SyntaxTrees, t => t.FilePath.Contains("InnerExtensions"));
    }

    [Fact]
    public void GeneratedCodeContainsNoReflectionOrEnumParse()
    {
        const string source = """
            using Trysac.EnumExtensionsGenerator;
            [EnumExtensions] public enum Color { Red, Green }
            """;
        var (compilation, _) = RunGenerator(source);
        var generatedTree = compilation.SyntaxTrees.Single(t => t.FilePath.Contains("ColorExtensions"));
        var text = generatedTree.ToString();

        Assert.DoesNotContain("System.Reflection", text);
        Assert.DoesNotContain("Enum.Parse", text);
    }

    [Fact]
    public void IncrementalCachingWorksForUnrelatedEdits()
    {
        const string initialSource = """
            using Trysac.EnumExtensionsGenerator;
            [EnumExtensions] public enum Color { Red, Green }
            public class Other { }
            """;
        var (compilation1, _) = RunGenerator(initialSource);

        var modifiedSource = initialSource + "\n// comment\n";
        var syntaxTree = CSharpSyntaxTree.ParseText(modifiedSource);
        var references = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string;
        var metadataReferences = references!
            .Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path))
            .ToList();
        var compilation2 = CSharpCompilation.Create(
            "TestAssembly",
            new[] { syntaxTree },
            metadataReferences,
            CompilationOptions);

        var generator = new EnumExtensionsGenerator();
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: new[] { generator.AsSourceGenerator() },
            additionalTexts: null,
            parseOptions: null,
            optionsProvider: null,
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));

        driver = driver.RunGeneratorsAndUpdateCompilation(compilation1, out _, out _);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation2, out _, out _);

        var runResult = driver.GetRunResult();
        var result = runResult.Results.Single();
        var outputReason = result.TrackedOutputSteps.SelectMany(step => step.Value).SelectMany(step => step.Outputs).First().Reason;
        Assert.True(outputReason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged);
    }

    private static readonly Lazy<Assembly> FlagsPermissionsAssembly = new(() =>
    {
        const string source = """
            using System;
            using Trysac.EnumExtensionsGenerator;
            [Flags]
            [EnumExtensions]
            public enum Permissions { None = 0, Read = 1, Write = 2, Execute = 4, Delete = 8 }
            """;
        return CompileAndLoad(source, out _);
    });

    [Property(MaxTest = 100)]
    public bool FlagsEnumToStringMatchesEnumToStringForRandomMask(byte maskByte)
    {
        var mask = maskByte % 16;
        var permissionsType = FlagsPermissionsAssembly.Value.GetType("Permissions")!;
        var value = Enum.ToObject(permissionsType, mask);
        var expected = value.ToString();
        var actual = InvokeStaticMethod<string>(FlagsPermissionsAssembly.Value, "PermissionsExtensions", "ToStringFast", value, false);
        return expected == actual;
    }

    [Fact]
    public void FlagsCompositeMembersDecomposeLikeEnumToString()
    {
        const string source = """
            using System;
            using Trysac.EnumExtensionsGenerator;
            [Flags]
            [EnumExtensions]
            public enum Permissions { A = 1, B = 2, C = 4, AB = A | B }
            """;
        var assembly = CompileAndLoad(source, out _);
        var permissionsType = assembly.GetType("Permissions")!;

        var combined = Enum.ToObject(permissionsType, 7);
        var actual = InvokeStaticMethod<string>(assembly, "PermissionsExtensions", "ToStringFast", combined, false);
        Assert.Equal("AB, C", actual);
        Assert.Equal(combined.ToString(), actual);
    }

    [Fact]
    public void SignedFlagsDecomposeLikeEnumToString()
    {
        const string source = """
            using System;
            using Trysac.EnumExtensionsGenerator;
            [Flags]
            [EnumExtensions]
            public enum Signed { All = -1, A = 1 }
            """;
        var assembly = CompileAndLoad(source, out _);
        var signedType = assembly.GetType("Signed")!;

        var minusThree = Enum.ToObject(signedType, -3);
        var actual = InvokeStaticMethod<string>(assembly, "SignedExtensions", "ToStringFast", minusThree, false);
        Assert.Equal("-3", actual);
        Assert.Equal(minusThree.ToString(), actual);

        var all = Enum.ToObject(signedType, -1);
        Assert.Equal("All", InvokeStaticMethod<string>(assembly, "SignedExtensions", "ToStringFast", all, false));
        Assert.Equal(all.ToString(), InvokeStaticMethod<string>(assembly, "SignedExtensions", "ToStringFast", all, false));

        var one = Enum.ToObject(signedType, 1);
        Assert.Equal("A", InvokeStaticMethod<string>(assembly, "SignedExtensions", "ToStringFast", one, false));
    }

    [Fact]
    public void FlagsCombinationUsesMemberValuesWhenRequested()
    {
        const string source = """
            using System;
            using System.Runtime.Serialization;
            using Trysac.EnumExtensionsGenerator;
            [Flags]
            [EnumExtensions]
            public enum Permissions
            {
                None = 0,
                [EnumMember(Value = "read-access")]
                Read = 1,
                [EnumMember(Value = "write-access")]
                Write = 2
            }
            """;
        var assembly = CompileAndLoad(source, out _);
        var permissionsType = assembly.GetType("Permissions")!;

        var combined = Enum.ToObject(permissionsType, 3);
        Assert.Equal("read-access, write-access", InvokeStaticMethod<string>(assembly, "PermissionsExtensions", "ToStringFast", combined, true));
        Assert.Equal("Read, Write", InvokeStaticMethod<string>(assembly, "PermissionsExtensions", "ToStringFast", combined, false));
    }

    [Fact]
    public void SpecialCharactersAndKeywordsAreEscapedInGeneratedSource()
    {
        const string source = """
            using System.Runtime.Serialization;
            using Trysac.EnumExtensionsGenerator;
            [EnumExtensions]
            public enum @class
            {
                [EnumMember(Value = "a\"b\\c\nd")]
                @int = 1,
                @string = 2
            }
            """;
        var assembly = CompileAndLoad(source, out _);
        var enumType = assembly.GetType("class")!;
        var extensionsType = assembly.GetType("classExtensions")!;
        var toStringFast = extensionsType.GetMethod("ToStringFast")!;
        var first = Enum.Parse(enumType, "int");

        Assert.Equal("int", toStringFast.Invoke(null, new object[] { first, false }));
        Assert.Equal("a\"b\\c\nd", toStringFast.Invoke(null, new object[] { first, true }));

        var parsed = InvokeStaticMethod<object>(assembly, "classExtensions", "ParseFast", "a\"b\\c\nd", false, true);
        Assert.Equal(first, parsed);

        var names = (System.Collections.Generic.IReadOnlyList<string>)extensionsType.GetProperty("Names")!.GetValue(null)!;
        Assert.Equal(2, names.Count);
        Assert.Equal("int", names[0]);
        Assert.Equal("string", names[1]);
    }

    [Fact]
    public void PublicNestedEnumsCompileWithUniqueExtensionClasses()
    {
        const string source = """
            using Trysac.EnumExtensionsGenerator;
            public class Outer
            {
                [EnumExtensions]
                public enum Inner { A, B }
            }
            public class OtherOuter
            {
                [EnumExtensions]
                public enum Inner { X, Y }
            }
            """;
        var assembly = CompileAndLoad(source, out var diagnostics);
        Assert.Empty(diagnostics);

        var innerType = assembly.GetType("Outer+Inner")!;
        var otherType = assembly.GetType("OtherOuter+Inner")!;
        var outerExtensions = assembly.GetType("Outer_InnerExtensions")!;
        var otherExtensions = assembly.GetType("OtherOuter_InnerExtensions")!;

        Assert.Equal("A", InvokeStaticMethod<string>(assembly, "Outer_InnerExtensions", "ToStringFast", Enum.Parse(innerType, "A"), false));
        Assert.Equal("Y", InvokeStaticMethod<string>(assembly, "OtherOuter_InnerExtensions", "ToStringFast", Enum.Parse(otherType, "Y"), false));
        Assert.NotNull(outerExtensions.GetMethod("ParseFast"));
        Assert.NotNull(otherExtensions.GetMethod("ParseFast"));
    }

    [Fact]
    public void FileLocalEnumReportsDiagnosticAndNoSource()
    {
        const string source = """
            using Trysac.EnumExtensionsGenerator;
            [EnumExtensions]
            file enum LocalEnum { A, B }
            """;
        var (compilation, diagnostics) = RunGenerator(source);
        Assert.Contains(diagnostics, d => d.Id == "ENX001");
        Assert.DoesNotContain(compilation.SyntaxTrees, t => t.FilePath.Contains("LocalEnumExtensions"));
    }
}
