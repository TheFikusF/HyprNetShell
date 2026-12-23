using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace HyprNetShell.Generators;

[Generator]
public sealed class ShaderGenerator : IIncrementalGenerator
{
    private sealed class Module
    {
        private readonly Dictionary<string, string[]> _definitions = new();
        private readonly Dictionary<string, string> _decorations = new();
        private readonly Dictionary<string, string> _members = new();

        public Dictionary<string, string> Inputs { get; } = new();
        public Dictionary<string, string> Outputs { get; } = new();
        public string? Block { get; private set; }
        public bool Sampler { get; private set; }

        public Module(string assembly, bool vertex)
        {
            // spirv-dis --raw-id keeps IDs independent of GLSL names. All declarations
            // precede the first function, including the block layout decorations.
            var stage = vertex ? "Vertex" : "Fragment";
            var entry = false;
            foreach (var line in assembly.Split('\n'))
            {
                var words = Tokens(line);
                if (words.Length == 0)
                {
                    continue;
                }

                if (words.Length >= 3 && words[2] == "OpFunction")
                {
                    break;
                }

                switch (words[0])
                {
                    case "OpEntryPoint":
                        Require(words[1] == stage && words[3] == "\"main\"", $"Expected {stage} main.");
                        entry = true;
                        break;
                    case "OpMemberName":
                        _members[words[1] + "." + words[2]] = words[3].Trim('"');
                        break;
                    case "OpMemberDecorate" when words[3] == "Offset":
                        _decorations[words[1] + "." + words[2] + ".Offset"] = words[4];
                        break;
                    case "OpDecorate":
                        _decorations[words[1] + "." + words[2]] = words.Length > 3 ? words[3] : "";
                        break;
                    default:
                        if (words.Length >= 3 && words[1] == "=")
                        {
                            _definitions.Add(words[0], words.Skip(2).ToArray());
                        }

                        break;
                }
            }

            Require(entry, $"Missing {stage} entry point.");
            foreach (var item in _definitions.Where(pair => pair.Value[0] == "OpVariable"))
            {
                var id = item.Key;
                var type = _definitions[item.Value[1]][2];
                var storage = item.Value[2];
                if (storage == "Input" || storage == "Output")
                {
                    if (_decorations.TryGetValue(id + ".Location", out var location))
                    {
                        var signature = TypeName(type) + (_decorations.ContainsKey(id + ".Flat") ? " flat" : "");
                        (storage == "Input" ? Inputs : Outputs).Add(location, signature);
                    }

                    continue;
                }

                if (storage == "Private")
                {
                    continue;
                }

                if (vertex)
                {
                    Require(storage == "PushConstant", "Vertex stage only supports viewport push constants.");
                }
                else
                {
                    var sampled = storage == "UniformConstant";
                    var binding = sampled ? "0" : "1";
                    Require((sampled || storage == "Uniform") && Decoration(id, "DescriptorSet") == "0" &&
                        Decoration(id, "Binding") == binding, $"Expected {storage} at set 0 binding {binding}.");
                    if (sampled)
                    {
                        var sampler = _definitions[type];
                        Require(!Sampler && sampler[0] == "OpTypeSampledImage", "Expected one combined image sampler.");
                        var image = _definitions[sampler[1]];
                        Require(image[0] == "OpTypeImage" && TypeName(image[1]) == "float" &&
                            string.Join(" ", image.Skip(2)) == "2D 0 0 0 1 Unknown", "Expected sampler2D.");
                        Sampler = true;
                        continue;
                    }
                }

                Require(Block == null && _decorations.ContainsKey(type + ".Block") &&
                    _definitions[type][0] == "OpTypeStruct", "Expected a single uniform or push constant block.");
                Block = type;
            }

            if (vertex)
            {
                Require(Block != null && _definitions[Block].Length == 2 &&
                    TypeName(_definitions[Block][1]) == "Vector2" && Decoration(Block + ".0", "Offset") == "0",
                    "Native viewport push constant must be a single vec2 at offset zero.");
            }
        }

        public void EmitBlock(StringBuilder source, string name, bool push = false)
        {
            var fields = new StringBuilder();
            var arrays = new StringBuilder();
            var constants = new StringBuilder();
            var types = _definitions[Block!];
            var size = 0;
            for (var i = 1; i < types.Length; i++)
            {
                var member = Block + "." + (i - 1).ToString(CultureInfo.InvariantCulture);
                var field = _members[member];
                if (field.Length > 1 && field[0] == 'u' && char.IsUpper(field[1]))
                {
                    field = field.Substring(1);
                }

                field = char.ToUpperInvariant(field[0]) + field.Substring(1);
                Require(SyntaxFacts.IsValidIdentifier(field), $"Invalid uniform name {field}.");
                var offset = Number(Decoration(member, "Offset"));
                var id = types[i];
                var definition = _definitions[id];
                var array = definition[0] == "OpTypeArray";
                var type = TypeName(array ? definition[1] : id);
                var bytes = type switch {
                    "Vector4" => 16,
                    "Vector3" => 12,
                    "Vector2" => 8,
                    _ => 4
                };
                if (array)
                {
                    var length = _definitions[definition[2]];
                    Require(length[0] == "OpConstant", $"Array {field} requires a fixed length.");
                    var count = Number(length[2]);
                    var stride = Number(Decoration(id, "ArrayStride"));
                    Require(count > 0 && stride >= bytes && stride % 16 == 0, $"Invalid std140 array {field}.");
                    arrays.AppendLine($@"    [StructLayout(LayoutKind.Sequential, Size = {stride})]
    public struct {field}Element
    {{
        public {type} Value;
    }}

    [InlineArray({count})]
    public struct {field}Buffer
    {{
        private {field}Element _first;
    }}
");
                    var constant = Regex.Replace(field, "([a-z0-9])([A-Z])", "$1_$2").ToUpperInvariant();
                    constants.AppendLine($"    public const int {constant}_LENGTH = {count};");
                    type = field + "Buffer";
                    bytes = checked(stride * count);
                }

                Require(offset >= size && offset % 4 == 0, $"Invalid or overlapping offset for {field}.");
                fields.AppendLine($"    [FieldOffset({offset})] public {type} {field};");
                size = checked(offset + bytes);
            }

            Require(size > 0 && size <= 16384, $"Unsupported {name} size {size}.");
            if (!push)
            {
                size = (size + 15) & ~15;
            }

            source.AppendLine($"[StructLayout(LayoutKind.Explicit, Size = {size})]");
            source.AppendLine($"internal partial struct {name}\n{{");
            source.Append(arrays).Append(constants).Append(fields).AppendLine("}");
        }

        private string Decoration(string id, string key) =>
            _decorations.TryGetValue(id + "." + key, out var value) ? value :
                throw new FormatException($"Missing {key} on {id}.");

        private string TypeName(string id)
        {
            var type = _definitions[id];
            return type[0] switch {
                "OpTypeFloat" when type[1] == "32" => "float",
                "OpTypeInt" when type[1] == "32" => type[2] == "1" ? "int" : "uint",
                "OpTypeVector" when TypeName(type[1]) == "float" && type[2] is "2" or "3" or "4" => "Vector" + type[2],
                _ => throw new FormatException($"Unsupported shader type {string.Join(" ", type)}.")
            };
        }
    }

    private static readonly DiagnosticDescriptor InvalidInterface = new("HNSVK001", "Invalid Vulkan shader interface",
        "{0}", "Shaders", DiagnosticSeverity.Error, true);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var files = context.AdditionalTextsProvider
            .Where(static file => file.Path.EndsWith(".spvasm", StringComparison.Ordinal))
            .Select(static (file, token) => (Name: Path.GetFileName(file.Path), Text: file.GetText(token)?.ToString() ?? ""))
            .Collect();
        var declarations = context.SyntaxProvider.ForAttributeWithMetadataName(
            "HyprNetShell.Rendering.ShaderAttribute",
            static (node, _) => node is ClassDeclarationSyntax,
            static (target, _) =>
            {
                var type = (INamedTypeSymbol)target.TargetSymbol;
                var syntax = (ClassDeclarationSyntax)target.TargetNode;
                var arguments = target.Attributes[0].ConstructorArguments;
                var valid = type.ContainingType == null && type.ContainingNamespace.ToDisplayString() == "HyprNetShell.Rendering" &&
                    type.Arity == 0 && type.IsSealed && type.DeclaredAccessibility == Accessibility.Internal &&
                    syntax.Modifiers.Any(SyntaxKind.PartialKeyword) && syntax.ParameterList == null;
                return (Name: type.Name, Valid: valid, Location: syntax.Identifier.GetLocation(),
                    Vertex: arguments.Length == 2 ? arguments[0].Value as string ?? "" : "",
                    Fragment: arguments.Length == 2 ? arguments[1].Value as string ?? "" : "");
            }).Collect();
        var pipelines = context.CompilationProvider.Select(static (compilation, _) =>
            compilation.GetTypeByMetadataName("HyprNetShell.Rendering.Pipeline")?.GetMembers()
                .OfType<IFieldSymbol>().Where(field => field.HasConstantValue).Select(field => field.Name)
                .ToImmutableArray() ?? ImmutableArray<string>.Empty);
        context.RegisterSourceOutput(files.Combine(declarations).Combine(pipelines),
            static (output, input) => Generate(output, input.Left.Left, input.Left.Right, input.Right));
    }

    private static void Generate(SourceProductionContext context, ImmutableArray<(string Name, string Text)> files,
        ImmutableArray<(string Name, bool Valid, Location Location, string Vertex, string Fragment)> declarations,
        ImmutableArray<string> expected)
    {
        if (files.IsEmpty && declarations.IsEmpty)
        {
            return;
        }

        var current = "Shader declarations";
        var diagnosticLocation = Location.None;
        try
        {
            var inputs = files.ToDictionary(file => file.Name, file => file.Text);
            var source = new StringBuilder(@"// <auto-generated/>
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
namespace HyprNetShell.Rendering;
");
            var creation = new StringBuilder();
            var modules = new Dictionary<string, Module>();
            var pipelines = new HashSet<string>();
            foreach (var declaration in declarations.OrderBy(item => item.Name, StringComparer.Ordinal))
            {
                diagnosticLocation = declaration.Location;
                current = declaration.Name;
                Require(declaration.Valid && current.EndsWith("Shader", StringComparison.Ordinal),
                    "Expected an internal sealed partial class named <Pipeline>Shader in HyprNetShell.Rendering.");
                var name = current.Substring(0, current.Length - "Shader".Length);
                Require(expected.Contains(name) && pipelines.Add(name), $"Unknown or duplicate pipeline {name}.");
                var vertex = Load(declaration.Vertex, ".vert");
                var layout = name switch {
                    "Colored" => new[] { "Vector2", "Vector4" },
                    "Rounded" => Enumerable.Repeat("Vector4", 6).ToArray(),
                    "Alpha" or "Emoji" => new[] { "Vector2", "Vector2" },
                    _ => new[] { "Vector2", "Vector2", "Vector4" }
                };
                var start = name == "Rounded" ? 1 : 0;
                Require(vertex.Inputs.Count == layout.Length, $"Unexpected vertex attribute count for {name}.");
                for (var i = 0; i < layout.Length; i++)
                {
                    var location = (start + i).ToString(CultureInfo.InvariantCulture);
                    Require(vertex.Inputs.TryGetValue(location, out var actual) && actual == layout[i],
                        $"{name} requires {layout[i]} at vertex input location {location} for hypr_vulkan.c.");
                }

                var fragment = Load(declaration.Fragment, ".frag");
                Require((fragment.Block != null) == (name is not ("Colored" or "Svg")),
                    $"Unexpected draw block layout for {name}.");
                foreach (var input in fragment.Inputs)
                {
                    Require(vertex.Outputs.TryGetValue(input.Key, out var output) && output == input.Value,
                        $"{name} requires {input.Value} at vertex output location {input.Key}.");
                }

                Require(fragment.Outputs.Count == 1 && fragment.Outputs.TryGetValue("0", out var color) && color == "Vector4",
                    "Expected one vec4 color output at location zero.");
                if (pipelines.Count == 1)
                {
                    vertex.EmitBlock(source, "FramePushConstants", true);
                }

                if (fragment.Block != null)
                {
                    fragment.EmitBlock(source, name + "Uniforms");
                }

                var baseType = fragment.Block == null ? "Shader" : $"Shader<{name}Uniforms>";
                source.AppendLine($"internal sealed partial class {name}Shader() : {baseType}(Pipeline.{name})\n{{");
                if (fragment.Sampler)
                {
                    source.AppendLine("    public const int SAMPLER_BINDING = 0;");
                }

                if (fragment.Block != null)
                {
                    source.AppendLine("    public const int UNIFORM_BINDING = 1;");
                }

                source.AppendLine("}");
                creation.AppendLine($"        Create(Pipeline.{name}, \"{declaration.Vertex}\", \"{declaration.Fragment}\");");

                Module Load(string stage, string suffix)
                {
                    Require(stage.EndsWith(suffix, StringComparison.Ordinal) && Regex.IsMatch(stage, @"^[A-Za-z0-9_-]+\.(vert|frag)$"),
                        $"Expected a stage name ending in {suffix}, got '{stage}'.");
                    current = stage + ".spvasm";
                    if (!modules.TryGetValue(current, out var module))
                    {
                        Require(inputs.ContainsKey(current), $"Missing module for {name}.");
                        module = new Module(inputs[current], suffix == ".vert");
                        modules.Add(current, module);
                    }

                    return module;
                }
            }

            current = "Shader declarations";
            diagnosticLocation = Location.None;
            var missing = expected.Except(pipelines).ToArray();
            Require(missing.Length == 0, $"Missing [Shader] declarations for {string.Join(", ", missing)}.");
            source.AppendLine($@"internal sealed unsafe partial class VulkanRenderer
{{
    private void CreatePipelines()
    {{
{creation}    }}
}}");
            context.AddSource("ShaderBindings.g.cs", SourceText.From(source.ToString(), Encoding.UTF8));
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException or
            IndexOutOfRangeException or KeyNotFoundException or OverflowException)
        {
            context.ReportDiagnostic(Diagnostic.Create(InvalidInterface, diagnosticLocation, $"{current}: {exception.Message}"));
        }
    }

    private static int Number(string value) => int.Parse(value, CultureInfo.InvariantCulture);

    private static string[] Tokens(string line) => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new FormatException(message);
        }
    }
}
