# Vulkan shader modules

The managed build requires `glslangValidator` and `spirv-dis` from SPIRV-Tools.
It compiles each stage as GLSL
450 for Vulkan and embeds the resulting SPIR-V under names such as
`HyprNetShell.Rendering.Shaders.textured.vert.spv`.

## Typed bindings

Declare each pipeline in `Rendering/ShaderModels/Shaders.cs`. The class name
matches the managed `Pipeline` entry followed by `Shader`. Stage names omit
the final `.glsl` extension.

```csharp
[Shader("textured.vert", "spherical-image.frag")]
internal sealed partial class SphereShader;
```

The build disassembles the same binaries it embeds. Roslyn's `ShaderGenerator`
infers sampler requirements, completes each partial class, and registers the
pipeline. It emits explicit-layout uniform structs, descriptor binding constants,
and the shared viewport push constant layout. Native code supplies the viewport.

Assign uniforms through the shader instance, for example
`shader.Uniforms.ImageSize = new Vector2(width, height)`. Array elements use
`shader.Uniforms.GradientPositions[i].Value` to preserve the reflected stride.
GLSL block booleans compile to unsigned 32-bit integers. Use `0u` or `1u`.
Flush a pending batch before changing its shader's uniforms.

`HNSVK001` indicates an incompatible shader interface. Supported uniform types
are 32-bit floats and integers, float vectors, and fixed arrays of these types.
Field names drop a leading `u` before an uppercase letter. A removed or renamed
field also breaks any C# use of its previous name.

Vertex stages take the viewport size in pixels as two floats at push constant
offset zero. Use a positive Vulkan viewport height. Textured stages pass UV at
location 0 and color at location 1. Fragment stages use descriptor set 0,
binding 0 for a combined image sampler and binding 1 for the std140 draw block
when needed. Array elements in the rounded shader use a 16-byte stride,
including scalar gradient positions.

After `./build.sh build`, run `dotnet run --project scripts/test-vulkan` inside
Hyprland. The test briefly creates a nearly transparent layer with a one-pixel
reservation and empty input regions. It checks pipeline creation, draw submission
and repeated presentation on every output. It does not compare rendered pixels.
